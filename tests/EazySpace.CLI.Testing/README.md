# EazyStorage CLI samples

Admin operations use the optional [EazyStorage.ClientSDK](../EazyStorage.ClientSDK/README.md) with the server's configured AdminKey. S3 probes retain separate bucket-scoped authentication. User accounts, user creation and password changes are no longer supported.

For a trusted LAN HTTP endpoint such as `http://192.168.10.11/`, explicitly set `S3:AllowInsecureHttp` to `true` alongside `S3:BaseUrl` in `appsettings.json` or `appsettings.local.json`. The included LAN configuration enables this opt-in for the ClientSDK, provisioning, and default management samples, including SDK-created storage clients. Omitted settings default to `false`; local settings override the main file, including an explicit `false`. HTTPS remains recommended: HTTP transmits administrator credentials and content unencrypted. Embedded URL credentials, query strings, and fragments remain prohibited by the SDK even with this opt-in.

## Administrator configuration

Set `Provisioning:AdminKey` in the gitignored `appsettings.local.json`, or set `EAZYSTORAGE_ADMIN_KEY`. The environment variable overrides file values. `--admin-key` can override this setting, but environment configuration is preferred to avoid secrets in command history. There are no default administrator credentials.

The current checkout has an empty `ClientSDKSample.cs` and no `ProvisioningSample.cs`; use the SDK examples for management and provisioning. The CLI's existing S3-only probes remain available.

If management requests return 401, verify the same AdminKey at `/login` and check that the proxy forwards the `Authorization` header. Never send AdminKey to S3 routes.

```powershell
dotnet run --project .\tests\EazySpace.CLI.Testing -- --aws-sdk-mode --base-url https://storage.example.com/
```

S3 probes read bucket-scoped `S3:Bucket`, `S3:AccessKey` and `S3:SecretKey`, with `EAZYSTORAGE_BUCKET`, `EAZYSTORAGE_ACCESS_KEY` and `EAZYSTORAGE_SECRET_KEY` overrides. Add `--keep-resources` to retain the uploaded probe object.

## Create a bucket and API key

Send `POST /api/provisioning` with `Authorization: Bearer <AdminKey>` and a body containing `bucketName`, optional `quotaGB`, and optional `allowEdit`. The response contains `bucket` and `apiKey`; no user fields are required or returned. See the SDK README for a typed example.


An S3 XML error containing `<BucketName>api</BucketName>` for the purge URL means the request reached the S3 catch-all rather than the admin purge endpoint. Do not sign the admin request with SigV4 to work around it. Publish/redeploy and restart the updated `EazyStorage.Service` at the configured base URL, and check that all proxy backends run that build. Rebuilding only the CLI does not deploy the service. Updated services reject missing `/api/...` routes with a clear 404 instead of an S3 credential error.

The recycle-bin endpoint requires AdminKey authentication and an exact, URL-encoded `key` query parameter. **Permanent deletion is irreversible and bypasses the normal recycle-bin retention period for that object and all its versions.** It never empties the entire recycle bin, rejects active/protected objects with 409, and preserves blobs shared by other objects. An already absent object returns 204; a missing bucket returns 404. S3-only probe modes use normal recycle-bin deletion without admin purging.

Duplicate bucket names return **409 Conflict** without partial creation. Bucket names are trimmed and limited to 63 characters. Store the returned S3 secret securely when created; GET cannot retrieve it later. Use the access key and secret with the service endpoint, bucket name, path-style addressing, and signing region `us-east-1` (unless configured otherwise).

If you use environment overrides, clear sensitive variables when finished:

```powershell
Remove-Item Env:EAZYSTORAGE_ADMIN_KEY -ErrorAction SilentlyContinue
```

See [administrator deployment](../../src/EazyStorage.Service/Deploy/README.md) for server configuration and migration precautions.
