# Architecture

This document describes EazyStorage's internal architecture, on-disk storage layout, database schema, authentication pipeline, and symmetric clustering design.

---

## Solution Modules

```mermaid
flowchart TB
    Service["EazyStorage.Service\n(ASP.NET Core 10 Host, S3 API, Admin API, Web UI, Cluster, Workers)"]
    Core["EazyStorage\n(Core Interfaces, StorageService, EF Core StorageDbContext, Entities, Migrations)"]
    CLI["EazySpace.CLI.Testing\n(S3 CLI Probe & Testing Harness)"]
    Tests["EazyStorage.Tests\n(xUnit Integration & Unit Tests)"]

    Service --> Core
    Tests --> Service
    Tests --> Core
```

- **`EazyStorage`**: Domain library holding core interfaces (`IStorageService`, `IObjectStorage`, `IRawObjectStorage`, `IClusterBlobRouter`, `IClusterLeaseService`), core storage operations (`StorageService` partial classes for upload, versioning, recycle bin, protection, retention, cleanup, and auditing), and the EF Core `StorageDbContext` + MariaDB migration history.
- **`EazyStorage.Service`**: Executable ASP.NET Core MVC & Web API service. Hosts the S3 protocol controller, `/api/*` management endpoints, Razor management portal, cookie + Basic/Bearer + AWS SigV4 auth layers, SSE-S3 encryption, background services, Prometheus/OpenTelemetry exporters, and symmetric cluster services.
- **`EazySpace.CLI.Testing`**: Standalone testing client for exercising S3 endpoints.
- **`EazyStorage.Tests`**: Automated test suite validating S3 compatibility, recycle bin, quotas, version retention, WORM protection, encryption, RBAC/API keys, monitoring, Swagger, cluster replication, and migrations.

---

## Content-Addressed On-Disk Storage Layout

Object payloads are stored under `<ContentRoot>/data` (mounted at `/app/data` in Docker):

```text
/app/data/
├── .node-identity                          # Persistent GUID tying this volume to its Cluster:NodeId
├── DataProtection-Keys/                    # Legacy XML keys (auto-imported into MariaDB on boot)
└── Buckets/
    └── <bucket-id-32-hex>/
        └── <sha256[0..2]>/
            └── <sha256[2..4]>/
                └── <sha256[4..6]>/
                    ├── <sha256>            # Content-addressed blob (plaintext or AES-256-GCM encrypted)
                    └── <sha256>.mt         # JSON recovery sidecar listing referencing object versions
```

Key design properties:
1. **Intra-bucket deduplication**: Identical content uploaded within a bucket shares one physical blob path, tracked via reference counts across `ObjectVersions` and `ObjectVersionStorageLocations`.
2. **Atomic writes**: Blobs are written to temporary files, hashed (SHA-256 + MD5 for S3 ETag compatibility), guarded by `DiskSpaceGuard`, and atomically moved into place.
3. **Recovery sidecars (`.mt`)**: Each blob maintains a `.mt` JSON metadata file recording referencing versions so storage metadata can be audited and reconciled.
4. **Safe blob deletion**: A physical blob is only unlinked once no active, recycled, or pending object version references it.

---

## Request Processing Pipeline

In `Program.cs`, incoming HTTP requests pass through:
1. **Forwarded Headers** (when `Proxy:TrustForwardedHeaders=true`)
2. **Global Exception Handler & ProblemDetails**
3. **OperationalContextMiddleware** (attaches correlation IDs and request telemetry)
4. **Swagger / OpenAPI** (`/swagger`, when `Swagger:Enabled=true`)
5. **Response Compression** (Brotli & Gzip, including XML responses)
6. **Static Files** (`Cache-Control: public,max-age=604800`)
7. **Routing & Rate Limiter** (`LoginRateLimit`, `AdminApiRateLimit`, `S3RateLimit`)
8. **Authentication & Authorization** (Cookie auth for Web Portal; `AdminApi` scheme for `/api/*`; AWS SigV4 inside `S3ProtocolController`; HMAC peer auth on `/internal/cluster/blobs/*`)
9. **ApiKeyAuditMiddleware** (logs verified S3 API key activity)
10. **Endpoints**:
    - `/health/live`, `/health/ready`
    - `/metrics` (Prometheus scrape endpoint)
    - `/api/*` (`AdminAPI` area)
    - `/internal/cluster/blobs/*` (peer-to-peer cluster blob plane)
    - Web UI areas (`/Dashboard`, `/Buckets`, `/Bucket`, `/ApiKeys`, `/Users`, `/Cluster`, `/Audit`, `/login`, `/logout`, `/account/password`)
    - `/` & `/{bucket}/{**key}` (`S3API` catch-all protocol controller)

---

## Database Schema (`StorageDbContext`)

All metadata lives in MariaDB via Pomelo EF Core (`StorageDbContext`):

| Table / DbSet | Purpose |
| --- | --- |
| `Buckets` | Bucket definitions, GB quotas (`QuotaBytes`), cached `UsedBytes`, lifecycle overrides, and CORS rules JSON. |
| `StoredObjects` | Logical object keys per bucket, current version pointer, soft-delete timestamp (`DeletedUtc`), protection flag, and WORM lock mode/expiry. |
| `ObjectFolders` | Materialized folder hierarchy per bucket for fast Explorer browsing and prefix navigation. |
| `ObjectVersions` | Immutable version history (`Size`, `BlobHash`, `ETag`, `IsEncrypted`, HTTP headers, `PurgePendingUtc`). |
| `ObjectVersionStorageLocations` | Per-node replica tracking (`ObjectVersionId`, `NodeId`, `PhysicalPath`, `ReplicaState`). |
| `ObjectTags` | Key/value S3 object tags (global query filter excludes soft-deleted objects). |
| `MultipartUploads` / `MultipartUploadParts` | In-progress multipart upload sessions and per-node part staging records. |
| `Users` | Web portal & Management API users (`Admin`, `Operator`, `Viewer`), password hashes, `SecurityStamp`, and lockout state. |
| `ApiKeys` / `ApiKeyBucketPermissions` | S3 API keys with encrypted secrets, grace-window previous secret, global/per-bucket permissions, suspension, expiry, and revocation. |
| `AuditLogs` | Structured audit trail for web, Management API, S3, and background actions with actor, IP, and correlation ID. |
| `CleanupRuns` / `CleanupFailures` | Persistent history of scheduled/manual cleanup runs and retryable purge errors. |
| `IntegrityScrubRuns` / `IntegrityScrubIssues` | Per-node SHA-256 scrub runs and unresolved corruption/missing-blob reports. |
| `ClusterNodes` / `ClusterSettings` | Registered cluster members, health/drain status, failure domains, and cluster replication/healing policy. |
| `ClusterLeases` | Database-backed distributed leader leases for background jobs (no Redis required). |
| `ClusterJoinTokens` | One-time join metadata generated when adding new nodes. |
| `PendingBlobDeletions` | Deferred blob deletion queue for temporarily offline nodes. |
| `DataProtectionKeys` | Shared ASP.NET Core DataProtection key ring stored in MariaDB. |

> **Global Query Filters:** `StoredObjects` filters `DeletedUtc == null`; `ObjectVersions` and `ObjectVersionStorageLocations` additionally filter `PurgePendingUtc == null`. Administrative recycle-bin and cleanup queries explicitly call `.IgnoreQueryFilters()`.

---

## Symmetric Cluster Architecture

EazyStorage avoids separate coordinator/metadata tiers by running the exact same stack on every server:

```mermaid
flowchart LR
    LB["Load Balancer (HAProxy / NGINX / Envoy)\nPort 8080"]
    LB --> N1
    LB --> N2
    LB --> N3

    subgraph N1["Node 1 (rack-a)"]
        App1["eazystore"]
        DB1[("MariaDB Galera")]
        Disk1[("Local Disk")]
        App1 --> DB1
        App1 --> Disk1
    end

    subgraph N2["Node 2 (rack-b)"]
        App2["eazystore"]
        DB2[("MariaDB Galera")]
        Disk2[("Local Disk")]
        App2 --> DB2
        App2 --> Disk2
    end

    subgraph N3["Node 3 (rack-c)"]
        App3["eazystore"]
        DB3[("MariaDB Galera")]
        Disk3[("Local Disk")]
        App3 --> DB3
        App3 --> Disk3
    end

    DB1 <-->|"Galera Sync\n(4567/4568/4444)"| DB2
    DB2 <-->|"Galera Sync"| DB3
    DB1 <-->|"Galera Sync"| DB3
    App1 <-->|"HMAC Peer Blob HTTP/2"| App2
    App2 <-->|"HMAC Peer Blob HTTP/2"| App3
    App1 <-->|"HMAC Peer Blob HTTP/2"| App3
```

### How Clustering Works
- **Node Identity & Membership**: On startup, `NodeIdentityStore` binds `/app/data/.node-identity` to `Cluster:NodeId` so two storage volumes cannot accidentally impersonate the same node. `ClusterHeartbeatService` updates node liveness in `ClusterNodes`.
- **Write Quorum & Placement**: `ClusterBlobRouter` writes locally and fans out raw encrypted/content-addressed blobs via `HttpClusterPeerClient` to peer nodes spread across distinct `FailureDomain` values until `MinWriteQuorum` (e.g., `W=2` out of `R=3`) is met.
- **Transparent Remote Reads**: If a node receives a `GET` for a blob not yet on its local disk (e.g., during online scale-out or recovery), `ClusterBlobRouter` streams the blob—including seekable HTTP `Range` slices via `RemoteSeekableBlobStream`—from a healthy peer holding a `Committed` replica.
- **Online Replication Healer**: `ClusterReplicationHealerBackgroundService` acquires a `ClusterLease`, detects versions with fewer committed healthy replicas than `DesiredReplicationFactor`, and triggers peer-to-peer pulls (`/internal/cluster/blobs/pull`) with SHA-256 verification.
- **Deferred Garbage Collection**: When a blob is purged while a peer node is offline, a `PendingBlobDeletions` row is queued. `ClusterPendingDeletionBackgroundService` drains deletions once the node returns.
- **Peer Security**: All `/internal/cluster/blobs/*` endpoints are protected by `ClusterPeerAuthorize` (HMAC authentication using `Cluster:SharedSecret`).
- **Galera Resilience**: `GaleraRetryHelper` handles transient Galera certification conflicts (`ER_LOCK_DEADLOCK` / `WSREP`) cleanly.

---

## Background Workers

| Hosted Service | Responsibility |
| --- | --- |
| `ClusterHeartbeatService` | Periodic node registration, heartbeat updates, and stale-node detection. |
| `ClusterReplicationHealerBackgroundService` | Backfills under-replicated object versions to meet `DesiredReplicationFactor`. |
| `ClusterPendingDeletionBackgroundService` | Retries deferred blob deletions on recovered cluster peers. |
| `DiskSpaceMonitor` | Polls storage volume capacity and fires low-space alerts via `DiskSpaceGuard`. |
| `RecycleBinCleanupService` | Runs lifecycle expiration, abandoned multipart cleanup, recycle-bin purge, version retention pruning, and bucket usage reconciliation. |
| `IntegrityScrubBackgroundService` | Verifies on-disk blobs against stored SHA-256 hashes in batches. |
| `ObjectVersionMetadataReconciliationService` | Reconciles `.mt` sidecar metadata with database version records. |
| `ApiKeyAuditCleanupService` | Cleans up aged API key audit artifacts per retention settings. |
