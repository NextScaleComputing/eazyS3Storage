# Storage Operations, Protection & Disaster Recovery

This guide explains how EazyStorage manages quotas, soft deletes, version retention, WORM locks, encryption at rest, integrity scrubbing, alerting, and disaster recovery.

---

## 1. Bucket Quota Accounting

- Quotas are configured per bucket in **decimal gigabytes** (`1 GB = 1,000,000,000 bytes`), including fractional values, or `null` for unlimited storage (default).
- **What counts toward quota:** All active versions, historical versions, and objects in the Recycle Bin.
- **Enforcement:** Uploads exceeding a bucket's remaining quota fail with `403 QuotaExceeded` (S3) or `409 Conflict` (Web/Admin). Lowering a bucket's quota never deletes existing objects.
- **Quota warnings:** When a bucket crosses `Alerting:QuotaWarningPercent` (default `85%`), EazyStorage dispatches a webhook alert if configured.
- **Reconciliation:** Bucket `UsedBytes` totals are reconciled on startup and during scheduled/manual cleanup runs (`POST /api/monitoring/cleanup/run`).

---

## 2. Recycle Bin (Soft Delete) & Permanent Purge

- Deleting an object via S3 `DELETE` or the Web Portal sets `StoredObject.DeletedUtc` to the current UTC timestamp. Repeated deletes do not reset the retention clock.
- Soft-deleted objects (and all their versions) disappear from normal S3 listings and downloads and appear in `/Buckets/{bucketId}/Recycle` and `GET /api/buckets/{id}/recycle-bin`.
- **Retention window:** Defaults to `Storage:RecycleBin:RetentionDays = 30` (can be overridden per bucket via `/api/buckets/{id}/lifecycle`).
- **Restoration:**
  - Admins and Operators can restore recycled objects before permanent purge via the UI or `POST /api/buckets/{id}/recycle-bin/{objectId}/restore`.
  - Uploading a new version to the exact same key also restores the object and appends a new version.
  - Restoration is refused if underlying blob files are missing; intact objects have their `.mt` recovery sidecars repaired before restoring.
- **Permanent Purge:**
  - Scheduled cleanup (`RecycleBinCleanupService`, default every `60` minutes) purges objects past their retention deadline.
  - Administrators can permanently purge a single recycled object immediately via `DELETE /api/buckets/{id}/recycle-bin?key=<url-encoded-key>`. This operation is irreversible, refuses active or protected objects (`409`), and preserves deduplicated blobs still referenced by other objects.
  - Failed purges are recorded in `CleanupFailures` and retried on subsequent cycles; exceeding `FailureAlertThreshold` (default `3`) triggers an alert.

---

## 3. Version Retention Policy

When `Storage:VersionRetention:Enabled` is `true` (default), background cleanup prunes excess historical versions per object while **always keeping the current version**:
- **Recent window (`RecentDays`, default `30`):** Retains up to `MaxRecentVersions` (default `100`) historical versions.
- **Older window (`> RecentDays`):** Retains up to `MaxOlderVersions` (default `10`) historical versions.
- Protected objects and versions under active WORM locks are never pruned.
- Per-bucket lifecycle overrides can customize expiration and retention behavior via `PUT /api/buckets/{id}/lifecycle`.

---

## 4. Object Protection & WORM Locks

EazyStorage offers two layers of immutability per object (`PUT /api/buckets/{bucketId}/objects/{objectId}/protection` and `/lock`):

1. **Boolean Object Protection**
   - Sets `isProtected = true` with an audit reason (up to 512 characters).
   - Blocks S3/UI deletion, recycle-bin purging, and automatic version pruning until explicitly removed by an Administrator.
2. **Timed WORM Object Lock (`Governance` / `Compliance`)**
   - Locks an object until `retainUntilUtc`.
   - **Governance mode**: Prevents standard deletion and pruning until expiry; administrators with explicit override authorization can manage governance policy.
   - **Compliance mode**: Strict WORM lock that cannot be shortened or bypassed before `retainUntilUtc`.

---

## 5. SSE-S3 Blob Encryption at Rest

Set `Storage:Encryption:MasterKey` (`Storage__Encryption__MasterKey`) to enable transparent **AES-256-GCM chunked envelope encryption** (default 64 KB chunks):
- Accepted master key formats: 32-byte Base64 string, 64-character hex string, or a passphrase derived via PBKDF2.
- **Backward compatible**: Existing plaintext blobs remain readable without re-encryption; new uploads are encrypted and return `x-amz-server-side-encryption: AES256`.
- **Seekable range reads**: Chunked framing allows HTTP `Range` requests to seek directly to the requested chunks without decrypting the entire object.
- **Zero-downtime key rotation**:
  1. Move the current `Storage:Encryption:MasterKey` value into `Storage:Encryption:PreviousMasterKeys` (`Storage__Encryption__PreviousMasterKeys__0`).
  2. Set the new key as `Storage:Encryption:MasterKey`.
  3. Restart the service. New uploads use the new master key while older blobs decrypt seamlessly with the retired key.

> **Critical:** Always back up `Storage:Encryption:MasterKey` (and any `PreviousMasterKeys`) in an external secret manager separate from your database and blob backups. Losing the master key makes encrypted blobs unrecoverable.

---

## 6. Integrity Scrubbing & Disk Space Guard

### Integrity Scrubber
- `IntegrityScrubBackgroundService` runs periodically (default every `24` hours, `BatchSize = 200`) and verifies every committed local blob against the expected SHA-256 hash stored in `ObjectVersions`.
- Missing blobs or hash mismatches are persisted in `IntegrityScrubIssues`, exposed in `/Dashboard/Operations`, `GET /api/operations/scrub`, and `eazystorage_integrity_issues_unresolved_total`.
- Run an immediate scrub at any time via `POST /api/operations/scrub`.

### Disk Space Guard
- `DiskSpaceMonitor` checks storage volume capacity every `Storage:DiskSpace:CheckIntervalSeconds` (default `60s`).
- If free space drops below `WarningFreePercent` (default `10%`), alerts are emitted.
- If free space drops below `MinimumFreeBytes` (default `1 GB`), `DiskSpaceGuard` rejects new uploads with `507 Insufficient Storage` to protect MariaDB and disk stability.

---

## 7. Alerting Webhooks & Audit Trail

- **Webhook Signing**: Configure `Alerting:Webhooks` with a `Secret` to receive `POST` JSON payloads with headers:
  - `X-EazyStorage-Event`: Event type name
  - `X-EazyStorage-Delivery`: Unique delivery GUID
  - `X-EazyStorage-Signature`: `sha256=<hex-hmac-sha256(secret, body)>`
- **Audit Logs**: All administrative mutations, authentication events, S3 bucket/object mutations, and cleanup actions are recorded in `AuditLogs` with actor, UTC timestamp, IP address, and OpenTelemetry correlation ID. Query via `/Audit` or `GET /api/audit`.

---

## 8. Backup & Disaster Recovery

A complete EazyStorage backup requires **four coordinated assets**:
1. **MariaDB database dump** (`eazystorage` schema, including `DataProtectionKeys`, `Buckets`, `StoredObjects`, `ObjectVersions`, `Users`, and `ApiKeys`).
2. **Storage volume (`/app/data`)** containing content-addressed `Buckets/` blobs, `.mt` sidecars, and `.node-identity`.
3. **Encryption master keys** (`Storage__Encryption__MasterKey` and `PreviousMasterKeys`, stored separately in a secret manager).
4. **Configuration & secrets** (`.env` / `appsettings` overrides).

### Built-in Scripts & Readiness Checks
- Check DR status before/after changes via `/Dashboard/Operations` or `GET /api/operations/dr/readiness`.
- Export a metadata & configuration manifest via `GET /api/operations/dr/manifest`.
- Ready-to-use backup and restore scripts are provided in `src/EazyStorage.Service/Deploy/`:
  - Linux / macOS: `backup-eazystorage.sh` and `restore-eazystorage.sh`
  - Windows PowerShell: `backup-eazystorage.ps1` and `restore-eazystorage.ps1`
- For clustered deployments, see the MariaDB Galera full power-loss recovery runbook in [src/EazyStorage.Service/Deploy/CLUSTER-GUIDE.md](../src/EazyStorage.Service/Deploy/CLUSTER-GUIDE.md).

---

## 9. Database Migrations Policy

- Schema updates are managed via **Entity Framework Core Migrations** in `src/EazyStorage/Infrastructure/Data/Migrations/`.
- Never run ad-hoc DDL statements directly against MariaDB outside of EF Core migrations.
- In multi-node Galera clusters, keep `Database__AutoMigrate=false` on peer nodes after bootstrapping to avoid concurrent DDL across nodes.
