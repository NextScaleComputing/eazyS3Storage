# EazyStorage

**EazyStorage** (`NextScaleComputing/eazyS3Storage`) is a self-hosted, S3-compatible object storage service built with **.NET 10**, **ASP.NET Core**, **Entity Framework Core**, and **MariaDB**. It runs seamlessly as a single node and scales symmetrically to a 3+ node cluster using MariaDB Galera synchronous metadata replication and peer-to-peer content-addressed blob replication—with zero Redis dependency.

---

## Key Features

### S3-Compatible Object Protocol
- **AWS Signature Version 4** (`Authorization` header and query-string **Presigned URLs**) with ±15 minute replay protection and streaming chunked uploads (`STREAMING-AWS4-HMAC-SHA256-PAYLOAD`).
- **Path-style addressing** compatible with AWS CLI, AWS SDKs (.NET, Python `boto3`, Go, JS), and standard S3 clients.
- **Core operations**: `ListBuckets`, `HeadBucket`, `CreateBucket`, `DeleteBucket`, `ListObjects` (v1 & v2 with `prefix`/`delimiter`), `PutObject`, `GetObject` (with HTTP `Range` support), `HeadObject`, `DeleteObject`, `CopyObject`, `DeleteObjects` (bulk delete), Object Tagging, **Versioning** (`?versions`, `?versionId=`), **Multipart Uploads** (up to 5 GB default), and **Per-Bucket CORS**.

### Storage Engine & Data Protection
- **Content-addressed storage**: SHA-256 deduplicated blobs with `.mt` recovery sidecars.
- **SSE-S3 encryption at rest**: Optional chunked **AES-256-GCM** envelope encryption with seekable `Range` reads and zero-downtime master key rotation (`PreviousMasterKeys`).
- **Soft-delete Recycle Bin**: Configurable retention window with web/API restore and permanent single-object admin purge.
- **Automated version retention**: Keeps recent and older historical versions under configurable caps (`100` recent / `10` older by default).
- **Object Protection & WORM Locks**: Boolean protection and timed **Governance** / **Compliance** retention locks.
- **Quotas & Disk Space Guard**: Per-bucket GB quotas (covering all versions and recycled objects) and automatic write protection when free disk space drops below threshold.
- **Background Integrity Scrubber**: Periodic SHA-256 verification of on-disk blobs against database metadata.

### Security, RBAC & Management
- **Multi-user RBAC Web Portal**: Built-in `Admin`, `Operator`, and `Viewer` roles with login lockout, security-stamp cookie invalidation, and Razor/Tailwind UI (`/Dashboard`, `/Buckets`, `/ApiKeys`, `/Users`, `/Cluster`, `/Dashboard/Operations`, `/Audit`).
- **Scoped S3 API Keys**: All-bucket or per-bucket grants (`ReadOnly`, `ReadWrite`, `FullAccess`), suspend/resume, secret rotation with configurable grace window, expiration, revocation, and usage auditing.
- **Management & Monitoring REST API** (`/api/*`) with interactive **OpenAPI / Swagger UI** (`/swagger`).
- **Rate limiting** per IP / access key / user for login, Admin API, and S3 routes.

### Symmetric Multi-Node Clustering
- **Identical node topology**: Every node runs `eazystore` + local `mariadb` (Galera) + local disk storage.
- **Configurable replication & quorum**: e.g., `R=3, W=2` across failure domains with HMAC-authenticated peer-to-peer blob streaming, distributed leases, automatic online backfill/healing, and queued offline-node garbage collection.
- **Database-backed DataProtection keys**: Login cookies and encrypted S3 API key secrets stay valid across all cluster nodes.

### Observability & Operations
- **Health endpoints**: `/health/live` and `/health/ready` (MariaDB + local storage checks).
- **Prometheus metrics**: `GET /metrics` (OpenMetrics / Prometheus 0.0.4 format).
- **OpenTelemetry**: Optional OTLP traces, metrics, and structured logs.
- **Signed Alert Webhooks**: HMAC-SHA256 webhook notifications for quota, disk, cleanup, and integrity events.
- **Backup & Disaster Recovery**: DR readiness checks, metadata manifest export, and PowerShell/Bash backup & restore scripts.

---

## Architecture Overview

```mermaid
flowchart LR
    Clients["S3 Clients / AWS CLI / SDKs"] --> Service
    Admins["Web Portal & REST Clients"] --> Service

    subgraph Service["EazyStorage.Service (.NET 10)"]
        S3["S3 Protocol API (/)"]
        Admin["Management API (/api/*) & Web UI"]
        Core["StorageService & ClusterBlobRouter"]
        Workers["Background Workers (Cleanup, Scrub, Healer, Monitor)"]
    end

    Core --> DB[("MariaDB / Galera Cluster\n(Buckets, Objects, Versions, Users, API Keys, Audit, Leases)")]
    Core --> Disk[("Local Content-Addressed Disk\n(/app/data/Buckets/<bucket>/<sha256> + .mt)")]
    Core <-->|"HMAC Peer Blob Sync\n(/internal/cluster/blobs/*)"| Peers["Peer EazyStorage Nodes"]
    Service --> Obs["Prometheus (/metrics), OTLP & Webhooks"]
```

---

## Repository Structure

| Path | Description |
| --- | --- |
| `src/EazyStorage/` | Core domain library: `IStorageService`, storage engine logic, EF Core `StorageDbContext`, entities, and MariaDB migrations. |
| `src/EazyStorage.Service/` | ASP.NET Core web host: S3 protocol controller, Management REST API, Razor Web UI, authentication/RBAC, symmetric clustering, encryption, background workers, and Prometheus/OpenTelemetry instrumentation. |
| `src/EazyStorage.Service/Deploy/` | Docker Compose manifests (single-node & symmetric Galera cluster), cluster setup guide, and backup/restore scripts. |
| `tests/EazySpace.CLI.Testing/` | Command-line S3 probe and testing utility. |
| `tests/EazyStorage.Tests/` | Integration and unit test suite (runs against disposable MariaDB databases) plus authenticated HTTP smoke test script. |
| `docs/` | Detailed architecture, API, storage operations, and configuration documentation. |

---

## Quick Start

### Option 1: Docker Compose (Single Node)

1. Ensure a MariaDB 11.4+ instance is reachable (or add a `mariadb` service in your compose stack).
2. Create an `.env` file beside `src/EazyStorage.Service/Deploy/docker-compose.yaml`:

```env
EAZYSTORAGE_ADMIN_USERNAME=admin
EAZYSTORAGE_ADMIN_PASSWORD=<strong-admin-password>
EAZYSTORAGE_S3_ACCESS_KEY=<default-s3-access-key>
EAZYSTORAGE_S3_SECRET_KEY=<default-s3-secret-key>
EAZYSTORAGE_ENCRYPTION_MASTER_KEY=<optional-32-byte-base64-key>
EAZYSTORAGE_METRICS_TOKEN=<optional-prometheus-bearer-token>
```

3. Update the `Database__*` settings in `docker-compose.yaml` (or supply via environment variables) to point to your MariaDB host and password, then start the service:

```bash
cd src/EazyStorage.Service/Deploy
docker compose up -d
```

4. Open the Web Portal at `http://localhost:8080/login` or Swagger UI at `http://localhost:8080/swagger`.

### Option 2: Run Locally with .NET 10 SDK

**Prerequisites:** [.NET 10 SDK](https://dotnet.microsoft.com/download) and MariaDB 11.4+.

1. Start a local MariaDB container:

```bash
docker run -d --name eazystorage-mariadb \
  -e MARIADB_ROOT_PASSWORD=local-dev-password \
  -e MARIADB_DATABASE=eazystorage \
  -p 127.0.0.1:3306:3306 \
  mariadb:11.4
```

2. Configure credentials via user secrets or environment variables (avoid committing real passwords):

```powershell
$env:Database__Host = "127.0.0.1"
$env:Database__Port = "3306"
$env:Database__Name = "eazystorage"
$env:Database__User = "root"
$env:Database__Password = "local-dev-password"
$env:Admin__Password = "change-me-admin-password"
$env:S3__DefaultAccessKey = "local-access-key"
$env:S3__DefaultSecretKey = "local-secret-key"

dotnet run --project src/EazyStorage.Service
```

### Option 3: Symmetric 3-Node Cluster (HA)

See [src/EazyStorage.Service/Deploy/CLUSTER-GUIDE.md](src/EazyStorage.Service/Deploy/CLUSTER-GUIDE.md) for step-by-step instructions on bootstrapping Node 1 and expanding online to 3+ nodes with MariaDB Galera and peer-to-peer blob replication.

---

## Using EazyStorage with AWS CLI

EazyStorage uses **path-style** bucket addressing and defaults to signing region `us-east-1`.

```bash
export AWS_ACCESS_KEY_ID="<your-access-key>"
export AWS_SECRET_ACCESS_KEY="<your-secret-key>"
export AWS_DEFAULT_REGION="us-east-1"

# Create a bucket
aws --endpoint-url http://localhost:8080 s3 mb s3://my-bucket

# Upload and list objects
aws --endpoint-url http://localhost:8080 s3 cp ./sample.txt s3://my-bucket/folder/sample.txt
aws --endpoint-url http://localhost:8080 s3 ls s3://my-bucket --recursive

# Download an object
aws --endpoint-url http://localhost:8080 s3 cp s3://my-bucket/folder/sample.txt ./downloaded.txt

# Generate a 1-hour presigned download URL
aws --endpoint-url http://localhost:8080 s3 presign s3://my-bucket/folder/sample.txt --expires-in 3600
```

> In production, always deploy behind HTTPS/TLS with `Proxy__TrustForwardedHeaders=true` and `Proxy__CookieSecurePolicy=Always`.

---

## Running Tests

Integration tests create and drop isolated `recycle_test_*` databases on a disposable MariaDB instance:

```bash
docker run --detach --rm --name eazystorage-test-db \
  -e MARIADB_ROOT_PASSWORD=recycle-tests-only \
  -p 127.0.0.1:13307:3306 \
  mariadb:11.4

dotnet test tests/EazyStorage.Tests/EazyStorage.Tests.csproj

docker stop eazystorage-test-db
```

See [tests/EazyStorage.Tests/README.md](tests/EazyStorage.Tests/README.md) for custom connection strings and running the authenticated HTTP smoke test script.

---

## Documentation

| Document | Contents |
| --- | --- |
| [Architecture](docs/architecture.md) | System components, content-addressed storage layout, database schema, request pipeline, and symmetric cluster internals. |
| [S3 Protocol API](docs/s3-api.md) | Supported S3 operations, AWS SigV4 / presigned URLs, multipart uploads, versioning, CORS, and SDK examples. |
| [Management & Monitoring API](docs/management-api.md) | Complete `/api/*` endpoint reference, authentication, Swagger, health probes, and Prometheus metrics. |
| [Storage Operations & DR](docs/storage-operations.md) | Quotas, recycle bin, version retention, object protection & WORM locks, SSE-S3 encryption, integrity scrubbing, alerting, and backup/restore. |
| [Configuration Reference](docs/configuration.md) | Complete `appsettings.json` and environment variable reference for single-node and clustered deployments. |
| [Symmetric Cluster Guide](src/EazyStorage.Service/Deploy/CLUSTER-GUIDE.md) | Deploying 1-node cluster-ready instances, expanding online to 3+ nodes, and Galera recovery runbooks. |
| [Deployment & Auth Bootstrap](src/EazyStorage.Service/Deploy/README.md) | Environment bootstrap credentials, RBAC role matrix, and single-node enterprise setup. |
| [Test Suite Guide](tests/EazyStorage.Tests/README.md) | Running MariaDB-backed integration tests and HTTP smoke tests. |

---

## Security Recommendations

- **Never leave fallback credentials active in production.** Set strong values for `Admin__Password`, `S3__DefaultAccessKey` / `S3__DefaultSecretKey`, `Database__Password`, and (in cluster mode) `Cluster__SharedSecret`.
- **Enable SSE-S3 at rest** by setting `Storage__Encryption__MasterKey` and backing it up in an external secret manager.
- **Persist `/app/data`** across container upgrades. Never commit runtime data directories (`src/EazyStorage.Service/data/`) or `DataProtection-Keys` to source control.
- **Isolate cluster internal routes**: Firewall `/internal/cluster/*` and MariaDB Galera ports (`4567`, `4568`, `4444`) so only cluster member IPs can reach them.
