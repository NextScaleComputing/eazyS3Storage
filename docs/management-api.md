# Management & Monitoring API

EazyStorage provides a RESTful administrator API under `/api/*` with interactive OpenAPI documentation at `/swagger` (JSON spec at `/swagger/v1/swagger.json`), alongside health probes and a Prometheus metrics endpoint.

---

## Authentication

All `/api/*` endpoints require **Administrator** authorization via either:
1. **HTTP Basic Auth**: Any enabled `Admin` user account (`Authorization: Basic <base64(username:password)>`).
2. **HTTP Bearer Auth**: The configured `APIKey` / `Admin:Password` (`Authorization: Bearer <key>`).

- Scoped S3 API keys are **not** accepted on `/api/*`.
- Rate limiting is enforced per authenticated admin / IP via `RateLimiting:AdminApiPermitLimit` (default 120 req/min).
- Always use HTTPS in production.

---

## Endpoint Reference

### Whole-System Monitoring (`/api/monitoring`)

| Method | Route | Description |
| --- | --- | --- |
| `GET` | `/api/monitoring/overview` | Full snapshot: system metadata, health checks, disk capacity, per-bucket storage totals, user/API key counts, cleanup status, and integrity scrub status. |
| `GET` | `/api/monitoring/health` | Runs `self`, `mariadb`, and `local-storage` health checks. |
| `GET` | `/api/monitoring/disk` | Storage volume total/free bytes, usage percent, warning threshold, and minimum-free floor. |
| `GET` | `/api/monitoring/storage` | Per-bucket storage usage, object counts, and quota utilization. |
| `GET` | `/api/monitoring/cleanup` | Cleanup policy, recent cleanup runs, and unresolved failures. |
| `POST` | `/api/monitoring/cleanup/run` | Triggers an immediate cleanup cycle (lifecycle expiration, abandoned multipart cleanup, recycle-bin purge, version retention pruning, and usage reconciliation). |

### Audit Logs (`/api/audit`)

| Method | Route | Description |
| --- | --- | --- |
| `GET` | `/api/audit` | Paginated audit log query supporting filters by `action`, `actor`, `correlationId`, `bucketId`, and UTC time range. |

### Buckets, Objects, Policies & Recycle Bin (`/api/buckets`)

| Method | Route | Description |
| --- | --- | --- |
| `GET` | `/api/buckets` | List all buckets with usage and quota metadata. |
| `GET` | `/api/buckets/{id}` | Get details for a single bucket by GUID. |
| `POST` | `/api/buckets` | Create a bucket (`quotaGB` optional; omit or `null` for unlimited; `1 GB = 1,000,000,000 bytes`). |
| `PUT` | `/api/buckets/{id}` | Update bucket metadata/description. |
| `DELETE` | `/api/buckets/{id}` | Delete an empty bucket (rejected with `409 Conflict` while active or recycled objects exist). |
| `PUT` | `/api/buckets/{id}/quota` | Set or remove (`null`) a bucket quota in GB. Lowering quota never deletes existing data. |
| `GET` | `/api/buckets/{id}/lifecycle` | Read per-bucket lifecycle overrides. |
| `PUT` | `/api/buckets/{id}/lifecycle` | Update per-bucket object expiration and recycle-bin/version retention overrides. |
| `GET` | `/api/buckets/{id}/cors` | Read per-bucket CORS rules. |
| `PUT` | `/api/buckets/{id}/cors` | Configure per-bucket CORS rules (`AllowedOrigins`, `AllowedMethods`, `AllowedHeaders`, `ExposeHeaders`, `MaxAgeSeconds`). |
| `GET` | `/api/buckets/{id}/objects` | Paginated list of active objects (supports `prefix` and search filters). |
| `GET` | `/api/buckets/{id}/recycle-bin` | Paginated list of soft-deleted objects currently in the bucket's recycle bin. |
| `POST` | `/api/buckets/{id}/recycle-bin/{objectId}/restore` | Restore a soft-deleted object from the recycle bin back to active storage. |
| `DELETE` | `/api/buckets/{id}/recycle-bin?key=<url-encoded-key>` | **Irreversibly** purge one recycled object and all its versions by exact key. Rejects active or protected objects with `409`. Preserves blobs shared by other objects. |

### Object Protection & WORM Locks (`/api/buckets/{bucketId}/objects/{objectId}/protection`)

| Method | Route | Description |
| --- | --- | --- |
| `GET` | `/api/buckets/{bucketId}/objects/{objectId}/protection` | Read boolean protection status and WORM lock state. |
| `PUT` | `/api/buckets/{bucketId}/objects/{objectId}/protection` | Enable or remove boolean protection (`isProtected`, `reason` up to 512 chars). Blocks deletion and version pruning. |
| `PUT` | `/api/buckets/{bucketId}/objects/{objectId}/protection/lock` | Set a timed WORM lock (`Governance` or `Compliance`) with `retainUntilUtc`. |

### Users (`/api/users`)

| Method | Route | Description |
| --- | --- | --- |
| `GET` | `/api/users` | List all web/management portal users. |
| `GET` | `/api/users/{id}` | Get user details by GUID. |
| `POST` | `/api/users` | Create a user (`Admin`, `Operator`, or `Viewer`). |
| `PUT` | `/api/users/{id}` | Update user role or enabled state (rotates `SecurityStamp` and invalidates active sessions). |
| `POST` | `/api/users/{id}/reset-password` | Reset a user's password (invalidates active sessions). |
| `POST` | `/api/users/{id}/unlock` | Clear login lockout on a user account. |
| `DELETE` | `/api/users/{id}` | Delete a non-system-managed user. |

### S3 API Keys (`/api/apikeys`)

| Method | Route | Description |
| --- | --- | --- |
| `GET` | `/api/apikeys` | List all S3 API keys and lifecycle statuses (secrets are never returned on `GET`). |
| `GET` | `/api/apikeys/{id}` | Get API key details and bucket grants. |
| `POST` | `/api/apikeys` | Create an S3 API key (`allBuckets` + `globalPermission`, or explicit per-bucket grants). **Returns the secret once.** |
| `PUT` | `/api/apikeys/{id}` | Update key name, description, expiry, or bucket permissions. |
| `POST` | `/api/apikeys/{id}/suspend` | Temporarily suspend an active API key. |
| `POST` | `/api/apikeys/{id}/resume` | Re-enable a suspended API key. |
| `POST` | `/api/apikeys/{id}/rotate` | Generate a new secret (returned once) with an optional `graceHours` (`0`–`720`) window where the previous secret stays valid. |
| `DELETE` | `/api/apikeys/{id}/previous-secret` | Immediately expire an active rotation grace window. |
| `POST` | `/api/apikeys/{id}/revoke` | Permanently revoke an API key. |
| `DELETE` | `/api/apikeys/{id}` | Permanently delete a revoked API key (must be revoked first). |

### Disaster Recovery & Integrity Scrubbing (`/api/operations`)

| Method | Route | Description |
| --- | --- | --- |
| `GET` | `/api/operations/dr/readiness` | Evaluate DR readiness (encryption status, default credential checks, backup prerequisites, unresolved scrub/cleanup issues). |
| `GET` | `/api/operations/dr/manifest` | Export a JSON DR manifest of configuration and metadata summaries. |
| `GET` | `/api/operations/scrub` | List recent integrity scrub runs and unresolved blob issues. |
| `POST` | `/api/operations/scrub` | Trigger an on-demand local SHA-256 integrity scrub. |

### Symmetric Cluster Management (`/api/cluster`)

| Method | Route | Description |
| --- | --- | --- |
| `GET` | `/api/cluster/status` | Inspect cluster nodes, health/drain states, replication policy, under-replicated version count, and pending deletion queue. |
| `PUT` | `/api/cluster/settings` | Update `DesiredReplicationFactor`, `MinWriteQuorum`, and healer throttle settings. |
| `POST` | `/api/cluster/nodes/{nodeId}/drain` | Mark a node as draining (avoids new primary placement while evacuating/maintaining). |
| `POST` | `/api/cluster/nodes/{nodeId}/activate` | Return a drained node to active healthy participation. |
| `DELETE` | `/api/cluster/nodes/{nodeId}` | Decommission and remove a node record from the cluster. |
| `POST` | `/api/cluster/join-tokens` | Generate join metadata / `.env` configuration for adding a new peer node. |
| `POST` | `/api/cluster/heal` | Trigger an on-demand replication healing pass to backfill under-replicated versions. |
| `POST` | `/api/cluster/gc` | Trigger an on-demand pass of the pending offline-node blob deletion queue. |

---

## Health Probes & Prometheus Metrics

### Health Endpoints (Anonymous)
- `GET /health/live` — Liveness probe (`self`).
- `GET /health/ready` — Readiness probe (`mariadb` + `local-storage`).

### Prometheus Metrics (`GET /metrics`)
Protected by `Authorization: Bearer <Metrics__ScrapeToken>` (or Admin API Basic/Bearer auth). Exports Prometheus `text/plain; version=0.0.4` gauges including:
- `eazystorage_buckets_total`, `eazystorage_bucket_used_bytes{bucket}`, `eazystorage_bucket_quota_bytes{bucket}`, `eazystorage_storage_used_bytes_total`
- `eazystorage_objects_active_total`, `eazystorage_objects_recycled_total`, `eazystorage_object_versions_total`, `eazystorage_multipart_uploads_active_total`
- `eazystorage_cleanup_failures_unresolved_total`, `eazystorage_integrity_issues_unresolved_total`, `eazystorage_integrity_last_run_timestamp_seconds`
- `eazystorage_users_total{role}`, `eazystorage_users_locked_total`, `eazystorage_apikeys_total{status}`
- `eazystorage_cluster_replication_factor`, `eazystorage_cluster_nodes{status}`, `eazystorage_cluster_under_replicated_versions_total`, `eazystorage_cluster_pending_deletions_total`
- `eazystorage_disk_total_bytes`, `eazystorage_disk_free_bytes`, `eazystorage_disk_free_percent`

---

## Quick Example (`curl`)

```bash
# Fetch whole-system monitoring overview
curl -u "admin:<password>" http://localhost:8080/api/monitoring/overview

# Create a bucket with a 50 GB quota
curl -X POST http://localhost:8080/api/buckets \
  -H "Authorization: Bearer <api-key>" \
  -H "Content-Type: application/json" \
  -d '{"name":"invoices","description":"Monthly PDF invoices","quotaGB":50}'

# Scrape Prometheus metrics
curl -H "Authorization: Bearer <metrics-scrape-token>" http://localhost:8080/metrics
```
