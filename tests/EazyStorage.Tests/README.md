# Storage operations integration tests

These tests use MariaDB for the real EF query filters, bulk updates, transactions, and cascading foreign keys. Object contents and recovery sidecars use an in-memory storage implementation with injectable failures.

Start an isolated database (do not use the application's database):

```powershell
docker run --detach --rm --name eazystorage-recycle-tests -e MARIADB_ROOT_PASSWORD=recycle-tests-only -p 127.0.0.1:13307:3306 mariadb:11.4
```

After MariaDB is ready, run `dotnet test tests/EazyStorage.Tests/EazyStorage.Tests.csproj` or use Visual Studio Test Explorer. Every test creates and drops its own randomly named `recycle_test_*` database. The database user needs create/drop database permissions.

For another isolated MariaDB server, set `EAZYSTORAGE_TEST_MARIADB` to its connection string. The database name is always replaced with a new test database name.

Remove the disposable database when finished:

```powershell
docker stop eazystorage-recycle-tests
```

## Application behavior

- S3 DELETE and the web UI set `StoredObject.DeletedUtc` to UTC now. Repeated deletes do not restart retention.
- Entire files, including all versions, disappear from normal listings and downloads.
- `/Buckets/{bucketId}/Recycle` lists recycled files and allows restoration by clearing `DeletedUtc`.
- `Storage:RecycleBin:RetentionDays` defaults to 30. `CleanupIntervalMinutes` defaults to 60. Configuration is validated at startup; restart the service after changing it.
- The worker checks on startup and periodically afterward. Expired files are eligible for permanent removal; cleanup may occur up to one interval later under normal conditions, and later if storage/database operations fail.
- Restoration is possible until cleanup removes file data. Uploading the same recycled key also restores the existing file and adds a version, preserving the application's existing behavior.
- Purge preserves blobs referenced by other active or recycled files and removes only the purged versions from shared recovery sidecars.
- Interrupted purges remain eligible for retry. Restore is refused when version data is missing; intact files have their recovery metadata repaired before restoration.
- Upload, recycle, restore, and purge mutations share a single-node lock. Do not run multiple application instances against the same storage/database.

## Quotas, retention, and monitoring

See [storage operations](../../docs/storage-operations.md) for quota accounting, the 100-recent-plus-10-older version policy, persistent cleanup snapshots, alerts, audit names, configuration, and deployment precautions.

The expanded suite covers quotas including recycled/duplicate versions, current-version retention, shared blobs, pending-deletion retries, bulk restore scoping, UTC date filters/totals, actor auditing, partial reclaimed-byte accounting, dashboard alerts, and the complete migration chain.

## Authenticated HTTP smoke test

`Invoke-StorageSmokeTest.ps1` exercises real rendered pages, login/antiforgery, quota changes and upload rejection, recycling, bulk restoration, and audit/monitoring UI. It creates resources; **run it only against a disposable test host/database**.

Launch the service against the disposable MariaDB above, using a separate content root under the test project's `bin` directory. Override `Database__Host`, `Database__Port`, `Database__Name`, `Database__User`, and `Database__Password` for that process. Configure `Admin__Password` for the host and the matching `EAZYSTORAGE_ADMIN_KEY` for the smoke test. Database credentials are unrelated to administrator login. Do not use the application database or its content/data directory.

Once the isolated host is listening, run:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/EazyStorage.Tests/Invoke-StorageSmokeTest.ps1 -BaseUri http://127.0.0.1:52739 -ConfirmIsolatedEnvironment
```

The execution-policy override applies only to the child process. The smoke test uses `EAZYSTORAGE_ADMIN_KEY` (or `-AdminKey`) for key-only web login and Bearer admin API requests. There are no default credentials. Stop the test host and disposable database afterward.

## Authentication policy

Web and admin API authentication verify the configured `Admin:Password` (or legacy `AdminKey` when the password is absent) without querying a user table. Web forms retain antiforgery protection. Admin API requests use `Authorization: Bearer <AdminKey>` with that credential; Basic `admin:<AdminKey>` is also accepted for compatibility. S3 credentials remain bucket-scoped and separate.

Authentication regressions cover exact key validation, malformed headers, key rotation, legacy-cookie rejection, antiforgery protection, safe redirects, and user-free provisioning. Model and migration tests verify user-table removal and storage-data preservation. Use a long randomly generated key, HTTPS, and restricted network access. See [administrator deployment](../../src/EazyStorage.Service/Deploy/README.md).
