# Configuration Reference

EazyStorage reads configuration using standard ASP.NET Core precedence:
1. `src/EazyStorage.Service/appsettings.json`
2. `appsettings.<ASPNETCORE_ENVIRONMENT>.json`
3. User Secrets (Development)
4. Environment variables (use double underscore `__` for nested keys, e.g., `Database__Password`)

---

## Core Authentication & Bootstrap Credentials

On startup, EazyStorage synchronizes two protected system-managed records into MariaDB:
- Default `Admin` user (`IsSystemManaged = true`)
- Default `AllBuckets` / `FullAccess` S3 API key (`IsSystemManaged = true`)

| Key (`appsettings.json`) | Environment Variable | Default | Description |
| --- | --- | --- | --- |
| `Admin:Username` | `Admin__Username` | `admin` | Username for the environment-managed default administrator. |
| `Admin:Password` | `Admin__Password` | *(fallback: `AdminKey` -> `APIKey` -> dev default)* | Password for the default administrator. **Always set a strong secret in Production.** |
| `APIKey` | `APIKey` | `""` | Optional shared Bearer key for `/api/*` and fallback for default Admin/S3 credentials. |
| `S3:SigningRegion` | `S3__SigningRegion` | `us-east-1` | AWS Signature V4 signing region expected by S3 clients. |
| `S3:ServiceName` | `S3__ServiceName` | `s3` | AWS Signature V4 service name. |
| `S3:DefaultAccessKey` | `S3__DefaultAccessKey` | *(fallback: `APIKey`)* | Access key ID for the default system-managed S3 API key. |
| `S3:DefaultSecretKey` | `S3__DefaultSecretKey` | *(fallback: `APIKey`)* | Secret key for the default system-managed S3 API key. |

> **Production Warning:** If the development fallback credential is still active when `ASPNETCORE_ENVIRONMENT=Production`, EazyStorage logs a prominent security warning on startup and flags it in `/api/operations/dr/readiness`.

---

## Database (MariaDB)

| Key | Environment Variable | Default | Description |
| --- | --- | --- | --- |
| `Database:Host` | `Database__Host` | `db` | MariaDB hostname or IP address. |
| `Database:Port` | `Database__Port` | `3306` | MariaDB TCP port. |
| `Database:Name` | `Database__Name` | `eazystorage` | MariaDB database name. |
| `Database:User` | `Database__User` | `root` | MariaDB username. |
| `Database:Password` | `Database__Password` | *(required)* | MariaDB password. Startup fails if missing. |
| `Database:AutoMigrate` | `Database__AutoMigrate` | `true` | Automatically applies EF Core migrations on startup. In multi-node Galera clusters, set `true` only on the bootstrap node and `false` on peers. |
| `Database:ResetOnStartup` | `Database__ResetOnStartup` | `false` | Drops, migrates, and seeds sample data on startup. **Blocked in Production by `DatabaseStartupSafety`.** |

---

## Storage Engine & Policies

### Uploads & Multipart

| Key | Environment Variable | Default | Description |
| --- | --- | --- | --- |
| `Storage:MaximumUploadBytes` | `Storage__MaximumUploadBytes` | `536870912` (512 MB) | Maximum single-PUT object size in bytes. Larger objects must use multipart upload. |
| `Storage:Multipart:ExpiryDays` | `Storage__Multipart__ExpiryDays` | `7` | Days before incomplete multipart uploads are automatically aborted and cleaned up. |
| `Storage:Multipart:MaxPartBytes` | `Storage__Multipart__MaxPartBytes` | `536870912` (512 MB) | Maximum size per individual multipart upload part. |
| `Storage:Multipart:MaxObjectBytes` | `Storage__Multipart__MaxObjectBytes` | `5368709120` (5 GB) | Maximum assembled size of a multipart object. |

### SSE-S3 Encryption at Rest

| Key | Environment Variable | Default | Description |
| --- | --- | --- | --- |
| `Storage:Encryption:MasterKey` | `Storage__Encryption__MasterKey` | `""` (disabled) | Primary master key for AES-256-GCM chunked blob encryption (32-byte Base64, 64-char Hex, or strong passphrase). |
| `Storage:Encryption:PreviousMasterKeys` | `Storage__Encryption__PreviousMasterKeys__0` | `[]` | Ordered list of retired master keys retained for seamless decryption during key rotation. |
| `Storage:Encryption:ChunkSizeBytes` | `Storage__Encryption__ChunkSizeBytes` | `65536` (64 KB) | Plaintext chunk size per AES-256-GCM frame (enables seekable HTTP `Range` downloads). |

### Recycle Bin

| Key | Environment Variable | Default | Description |
| --- | --- | --- | --- |
| `Storage:RecycleBin:RetentionDays` | `Storage__RecycleBin__RetentionDays` | `30` | Default days a soft-deleted object remains restorable before permanent purge (`1`–`36500`). |
| `Storage:RecycleBin:CleanupIntervalMinutes` | `Storage__RecycleBin__CleanupIntervalMinutes` | `60` | Interval between background cleanup runs (`1`–`1440`). |
| `Storage:RecycleBin:FailureAlertThreshold` | `Storage__RecycleBin__FailureAlertThreshold` | `3` | Unresolved cleanup failure count that triggers alerts (`1`–`100`). |

### Version Retention

| Key | Environment Variable | Default | Description |
| --- | --- | --- | --- |
| `Storage:VersionRetention:Enabled` | `Storage__VersionRetention__Enabled` | `true` | Enables automatic pruning of historical object versions during cleanup. |
| `Storage:VersionRetention:RecentDays` | `Storage__VersionRetention__RecentDays` | `30` | Age cutoff distinguishing recent vs. older versions (`1`–`36500`). |
| `Storage:VersionRetention:MaxRecentVersions` | `Storage__VersionRetention__MaxRecentVersions` | `100` | Maximum historical versions retained within `RecentDays` (`1`–`10000`). |
| `Storage:VersionRetention:MaxOlderVersions` | `Storage__VersionRetention__MaxOlderVersions` | `10` | Maximum historical versions retained older than `RecentDays` (`1`–`10000`). |

### Integrity Scrubber & Disk Space Guard

| Key | Environment Variable | Default | Description |
| --- | --- | --- | --- |
| `Storage:IntegrityScrub:Enabled` | `Storage__IntegrityScrub__Enabled` | `true` | Enables background SHA-256 blob verification. |
| `Storage:IntegrityScrub:IntervalHours` | `Storage__IntegrityScrub__IntervalHours` | `24` | Hours between scheduled scrub runs (`1`–`720`). |
| `Storage:IntegrityScrub:BatchSize` | `Storage__IntegrityScrub__BatchSize` | `200` | Storage location rows verified per batch (`10`–`5000`). |
| `Storage:DiskSpace:MinimumFreeBytes` | `Storage__DiskSpace__MinimumFreeBytes` | `1073741824` (1 GB) | Minimum free volume bytes required; writes fail with HTTP 507 below this floor. |
| `Storage:DiskSpace:WarningFreePercent` | `Storage__DiskSpace__WarningFreePercent` | `10` | Free-space percentage below which low-disk warnings and alerts fire (`1`–`99`). |
| `Storage:DiskSpace:CheckIntervalSeconds` | `Storage__DiskSpace__CheckIntervalSeconds` | `60` | Polling interval for disk capacity checks (`5`–`3600`). |

---

## Symmetric Clustering (`Cluster`)

| Key | Environment Variable | Default | Description |
| --- | --- | --- | --- |
| `Cluster:Enabled` | `Cluster__Enabled` | `false` | Enables symmetric multi-node clustering, distributed leases, and peer blob routing. |
| `Cluster:NodeId` | `Cluster__NodeId` | `node-1` | Unique node identifier (max 64 chars), permanently bound to `/app/data/.node-identity`. |
| `Cluster:AdvertiseEndpoint` | `Cluster__AdvertiseEndpoint` | `null` | Base HTTP(S) URL peers use to reach this node (e.g., `http://192.168.10.11:8080`). |
| `Cluster:InternalPort` | `Cluster__InternalPort` | `null` | Optional dedicated internal port for peer traffic (`1`–`65535`). |
| `Cluster:SharedSecret` | `Cluster__SharedSecret` | `null` | Shared HMAC secret authenticating `/internal/cluster/blobs/*`. **Required in Production when `Cluster:Enabled=true`.** |
| `Cluster:FailureDomain` | `Cluster__FailureDomain` | `default` | Rack/host/zone label used for replica placement diversity (max 64 chars). |
| `Cluster:HeartbeatIntervalSeconds` | `Cluster__HeartbeatIntervalSeconds` | `15` | Node heartbeat interval (`5`–`300`). |
| `Cluster:PeerRequestTimeoutSeconds` | `Cluster__PeerRequestTimeoutSeconds` | `120` | Timeout for peer blob transfers (`5`–`600`). |
| `Cluster:AllowSelfSignedPeerTls` | `Cluster__AllowSelfSignedPeerTls` | `false` | Allows self-signed certificates for peer-to-peer HTTPS traffic. |
| `Cluster:GaleraPeers` | `Cluster__GaleraPeers` | `null` | Comma-separated MariaDB Galera peer IP list surfaced in cluster management UI/API. |

---

## Reverse Proxy, Rate Limiting & Swagger

| Key | Environment Variable | Default | Description |
| --- | --- | --- | --- |
| `Proxy:TrustForwardedHeaders` | `Proxy__TrustForwardedHeaders` | `false` | Processes `X-Forwarded-For`, `X-Forwarded-Proto`, and `X-Forwarded-Host`. Enable behind NGINX/HAProxy/Traefik. |
| `Proxy:KnownProxies` | `Proxy__KnownProxies__0` | `[]` | Explicit list of trusted proxy IP addresses. When empty and `TrustForwardedHeaders=true`, all proxies are trusted. |
| `Proxy:CookieSecurePolicy` | `Proxy__CookieSecurePolicy` | `SameAsRequest` | Auth cookie security policy (`SameAsRequest`, `Always`, `None`). Set `Always` behind HTTPS termination. |
| `RateLimiting:Enabled` | `RateLimiting__Enabled` | `true` | Enables fixed-window (1-minute) rate limiting. |
| `RateLimiting:LoginPermitLimit` | `RateLimiting__LoginPermitLimit` | `20` | Max login attempts per IP per minute (`1`–`100000`). |
| `RateLimiting:AdminApiPermitLimit` | `RateLimiting__AdminApiPermitLimit` | `120` | Max `/api/*` requests per admin/IP per minute (`1`–`100000`). |
| `RateLimiting:S3PermitLimit` | `RateLimiting__S3PermitLimit` | `600` | Max S3 requests per access key (or IP) per minute (`1`–`1000000`). |
| `Swagger:Enabled` | `Swagger__Enabled` | `true` | Enables `/swagger` and `/swagger/v1/swagger.json`. |

---

## Observability & Alerting

| Key | Environment Variable | Default | Description |
| --- | --- | --- | --- |
| `Metrics:ScrapeToken` | `Metrics__ScrapeToken` | `""` | Bearer token for Prometheus scraping `GET /metrics`. Admin credentials also work. |
| `OpenTelemetry:Otlp:Endpoint` | `OpenTelemetry__Otlp__Endpoint` | `""` | Optional OTLP collector URL (e.g., `http://otel-collector:4317`) for traces, metrics, and logs. |
| `Alerting:QuotaWarningPercent` | `Alerting__QuotaWarningPercent` | `85` | Bucket quota utilization threshold (%) that triggers webhook warnings. |
| `Alerting:Webhooks` | `Alerting__Webhooks__0__*` | `[]` | List of webhook targets with `Name`, `Url`, optional HMAC `Secret`, and `Events` filter (`["*"]` or specific event names). |

### Example Webhook Configuration

```json
{
  "Alerting": {
    "QuotaWarningPercent": 85,
    "Webhooks": [
      {
        "Name": "ops-alerts",
        "Url": "https://hooks.example.internal/eazystorage",
        "Secret": "replace-with-random-hmac-secret",
        "Events": ["*"]
      }
    ]
  }
}
```
