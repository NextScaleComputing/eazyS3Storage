# EazyStorage Enterprise Authentication & API Keys Configuration

EazyStorage supports multi-user RBAC (`Users` table) and full-lifecycle S3 API keys (`ApiKeys` + `ApiKeyBucketPermissions` tables) while preserving zero-friction environment bootstrap credentials on startup.

## Environment Bootstrap Credentials

On every startup, EazyStorage automatically synchronizes two protected system-managed records into MariaDB:

1. **Default Administrator User (`Users`, `IsSystemManaged = true`, role `Admin`)**
   - `Admin__Username` (default: `admin`)
   - `Admin__Password` (fallback chain: `AdminKey` -> `APIKey` -> `P@ssw0rd@1`)
   - Always unlocked, enabled, and synced to the configured password on restart. Protected from deletion, disabling, demotion, or UI password edits.

2. **Default S3 API Key (`ApiKeys`, `IsSystemManaged = true`, `AllBuckets = true`, `FullAccess`)**
   - `S3__DefaultAccessKey` and `S3__DefaultSecretKey` (fallback chain: `APIKey` for both -> `P@ssw0rd@1`)
   - Grants all-bucket S3 access including bucket creation. Protected from UI/API mutation, suspension, or revocation.

> If the fallback `P@ssw0rd@1` is still active when `ASPNETCORE_ENVIRONMENT=Production`, EazyStorage logs a prominent security warning on startup. Always set strong secrets via environment variables or Docker secrets before deploying to production.

### Docker Compose

Create a private `.env` file beside `docker-compose.yaml`:

```env
EAZYSTORAGE_ADMIN_USERNAME=admin
EAZYSTORAGE_ADMIN_PASSWORD=<strong-admin-password>
EAZYSTORAGE_S3_ACCESS_KEY=<default-s3-access-key>
EAZYSTORAGE_S3_SECRET_KEY=<default-s3-secret-key>
# Or set EAZYSTORAGE_API_KEY=<shared-key> as a single fallback for both
```

Persist `/app/data` across container replacements so stored objects and ASP.NET Core DataProtection keys (used to encrypt S3 API key secrets at rest) remain intact.

## Roles & Access Control

- **Admin**: Full portal and Management API access — Users, API Keys, Audit Logs, Cleanup Monitoring, Bucket CRUD/Quota/Edit, Object Protection, Recycle Bin, and Explorer.
- **Operator**: Dashboard, Buckets view, Explorer (browse, download, upload, soft-delete), and Recycle Bin view/restore.
- **Viewer**: Dashboard, Buckets view, and Explorer read-only (browse & download).

Disabling a user, changing their role, or resetting their password immediately rotates their `SecurityStamp` and invalidates active web cookies.

## Management API (`/api/*`)

- Accepts **HTTP Basic Auth** using any enabled `Admin` user (`username:password`) OR **Bearer Auth** using the configured `APIKey` (backward compatibility).
- Scoped S3 API keys cannot authenticate against `/api/*`.
- Endpoints include `/api/buckets` (CRUD, quota, `/lifecycle`, `/cors`), `/api/buckets/{bucketId}/objects/{objectId}/protection` (boolean protection + `/lock` WORM Governance/Compliance), `/api/users`, `/api/apikeys` (full lifecycle), and `/api/operations` (`/dr/readiness`, `/dr/manifest`, `/scrub`).

## Single-Node Enterprise Features

- **SSE-S3 Blob Encryption at Rest**: Set `Storage__Encryption__MasterKey` (32-byte Base64, 64-char Hex, or passphrase) to enable chunked AES-256-GCM envelope encryption. Existing plaintext blobs remain readable seamlessly, and HTTP `Range` downloads remain seekable. Add old keys to `Storage__Encryption__PreviousMasterKeys__0` when rotating.
- **S3 Protocol**: Supports AWS SigV4 with ±15 min replay protection, query-string **Presigned URLs**, **Multipart Upload** (up to 5 GB default, abandoned uploads cleaned after 7 days), **`ListBuckets` (`GET /`)**, **`DeleteBucket`**, **Versioning** (`?versions`, `?versionId=`), and **Per-Bucket CORS** (`OPTIONS` preflight).
- **Observability & Alerting**: Scrape `GET /metrics` (Prometheus 0.0.4) with `Authorization: Bearer <Metrics__ScrapeToken>` or Admin API auth. Configure `Alerting__Webhooks` for HMAC-SHA256 signed webhook notifications.
- **Backup & Disaster Recovery**: Check `/Dashboard/Operations` (or `GET /api/operations/dr/readiness`), export manifests via `GET /api/operations/dr/manifest`, and run `backup-eazystorage.ps1` / `backup-eazystorage.sh` (and matching `restore-*` scripts) in this directory to back up MariaDB + `/app/data` + `DataProtection-Keys` together.
