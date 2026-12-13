# S3 Protocol API

EazyStorage exposes an **Amazon S3-compatible HTTP API** directly at the root path (`/`) using **path-style** bucket addressing (`/{bucket}/{key}`).

---

## Authentication & Permissions

### AWS Signature Version 4 (SigV4)
All S3 requests must be authenticated using **AWS Signature V4**:
- **Header-based signing** (`Authorization: AWS4-HMAC-SHA256 ...`) with `X-Amz-Date` and `X-Amz-Content-Sha256` (including `UNSIGNED-PAYLOAD` and `STREAMING-AWS4-HMAC-SHA256-PAYLOAD` chunked uploads).
- **Query-string Presigned URLs** (`X-Amz-Algorithm`, `X-Amz-Credential`, `X-Amz-Date`, `X-Amz-Expires`, `X-Amz-SignedHeaders`, `X-Amz-Signature`).
- **Default signing region / service**: `us-east-1` / `s3` (configurable via `S3:SigningRegion` and `S3:ServiceName`).
- **Replay protection**: Requests outside ±15 minutes of server UTC time are rejected.
- **Zero-downtime key rotation**: During a rotated API key's grace window, both the current and previous secret are accepted seamlessly.

### API Key Permission Levels
Scoped S3 API keys are managed in `/ApiKeys` or `/api/apikeys` with either global (`AllBuckets = true`) or per-bucket grants:

| Permission | Allowed S3 Operations |
| --- | --- |
| `ReadOnly` | `ListBuckets` (authorized buckets only), `HeadBucket`, `ListObjects` (v1/v2), `ListObjectVersions`, `ListMultipartUploads`, `HeadObject`, `GetObject` (current & historical versions), `GetObjectTagging`, `ListParts`. |
| `ReadWrite` | Everything in `ReadOnly`, plus `PutObject`, `CopyObject`, `DeleteObject` (soft-delete to recycle bin), `DeleteObjects` (bulk soft-delete), `DeleteObjectVersion`, `PutObjectTagging`, `DeleteObjectTagging`, and Multipart Upload lifecycle (`Initiate`, `UploadPart`, `Complete`, `Abort`). |
| `FullAccess` | Everything in `ReadWrite`, plus `CreateBucket` (`PUT /{bucket}`) and `DeleteBucket` (`DELETE /{bucket}`). |

> **Note:** S3 API keys cannot access the Management API (`/api/*`) or Web Portal. Conversely, Management API Bearer/Basic credentials should never be sent to S3 routes.

---

## Supported S3 Operations

### Service & Bucket Operations

| Operation | Method & Path | Notes |
| --- | --- | --- |
| `ListBuckets` | `GET /` | Returns buckets the API key is authorized to read. (Unauthenticated browser requests with `Accept: text/html` redirect to `/login`.) |
| `HeadBucket` | `HEAD /{bucket}` | Returns `204 No Content` if the bucket exists and is accessible. |
| `CreateBucket` | `PUT /{bucket}` | Requires `FullAccess`. Bucket names are trimmed and max 63 characters. |
| `DeleteBucket` | `DELETE /{bucket}` | Requires `FullAccess`. Fails with `409 BucketNotEmpty` if any active or recycled objects remain. |
| `ListObjects` (v1) | `GET /{bucket}?prefix=&delimiter=&marker=&max-keys=` | SQL-side bounded pagination (up to 1,000 keys per page) with common prefix collapsing. |
| `ListObjectsV2` | `GET /{bucket}?list-type=2&prefix=&delimiter=&start-after=&continuation-token=&max-keys=` | Recommended listing mode for modern AWS SDKs. |
| `ListObjectVersions` | `GET /{bucket}?versions&prefix=&key-marker=&max-keys=` | Lists active objects and their version history. |
| `ListMultipartUploads` | `GET /{bucket}?uploads` | Lists active, incomplete multipart uploads in the bucket. |
| `DeleteObjects` (Bulk) | `POST /{bucket}?delete` | Multi-object XML soft-delete (validates `Content-MD5` if supplied). Protected/locked keys return per-key errors. |
| CORS Preflight | `OPTIONS /{bucket}` or `OPTIONS /{bucket}/{key}` | Evaluated against the bucket's configured CORS rules. |

### Object Operations

| Operation | Method & Path | Notes |
| --- | --- | --- |
| `PutObject` | `PUT /{bucket}/{key}` | Supports `Content-Type`, `Content-Disposition`, `Cache-Control`, and `x-amz-meta-*` user metadata. Returns `ETag`, `x-amz-version-id`, and `x-amz-server-side-encryption: AES256` (when SSE-S3 is enabled). Enforces `Storage:MaximumUploadBytes` (default 512 MB), bucket quota, and disk free-space floor. |
| `CopyObject` | `PUT /{bucket}/{key}` with `x-amz-copy-source` | Copies across keys or buckets (requires `ReadOnly` on source bucket, `ReadWrite` on destination). Supports `x-amz-metadata-directive` (`COPY` / `REPLACE`) and conditional `x-amz-copy-source-if-match` / `if-none-match`. |
| `HeadObject` | `HEAD /{bucket}/{key}[?versionId=<guid>]` | Returns object metadata, `ETag`, `Content-Length`, `Content-Type`, `x-amz-version-id`, and custom `x-amz-meta-*` headers. |
| `GetObject` | `GET /{bucket}/{key}[?versionId=<guid>]` | Streams object data with full HTTP `Range` support (including seekable ranges over encrypted blobs and remote cluster replicas). |
| `DeleteObject` | `DELETE /{bucket}/{key}` | Soft-deletes the object into the bucket's Recycle Bin (`DeletedUtc`). Blocked with `403 AccessDenied` if protected or under an active WORM lock. |
| `DeleteObjectVersion` | `DELETE /{bucket}/{key}?versionId=<guid>` | Removes a specific object version unless protected/locked. |

### Multipart Upload Operations

| Operation | Method & Path | Notes |
| --- | --- | --- |
| `CreateMultipartUpload` | `POST /{bucket}/{key}?uploads` | Initiates a multipart session and returns an `UploadId`. |
| `UploadPart` | `PUT /{bucket}/{key}?partNumber=<n>&uploadId=<id>` | Uploads a part (up to `Storage:Multipart:MaxPartBytes`, default 512 MB). Returns part MD5 `ETag`. |
| `ListParts` | `GET /{bucket}/{key}?uploadId=<id>` | Lists uploaded parts for an active upload session. |
| `CompleteMultipartUpload` | `POST /{bucket}/{key}?uploadId=<id>` | Assembles parts (up to `Storage:Multipart:MaxObjectBytes`, default 5 GB) into a new object version and verifies part ETags. |
| `AbortMultipartUpload` | `DELETE /{bucket}/{key}?uploadId=<id>` | Cancels an upload session and removes staged part blobs. |

### Object Tagging

| Operation | Method & Path |
| --- | --- |
| `GetObjectTagging` | `GET /{bucket}/{key}?tagging` |
| `PutObjectTagging` | `PUT /{bucket}/{key}?tagging` |
| `DeleteObjectTagging` | `DELETE /{bucket}/{key}?tagging` |

---

## Error Codes & Rate Limiting

S3 endpoints return standard S3 XML error payloads (`<Error><Code>...</Code><Message>...</Message></Error>`), including:
- `400 Bad Request`: `InvalidRequest`, `InvalidArgument`, `EntityTooLarge`, `XAmzContentSHA256Mismatch`
- `403 Forbidden`: `AccessDenied`, `QuotaExceeded`, `SignatureDoesNotMatch`
- `404 Not Found`: `NoSuchBucket`, `NoSuchKey`, `NoSuchVersion`, `NoSuchUpload`
- `409 Conflict`: `BucketNotEmpty`
- `429 Too Many Requests`: Triggered when exceeding `RateLimiting:S3PermitLimit` (default 600 requests/min per access key)
- `503 Service Unavailable`: Cluster write quorum (`MinWriteQuorum`) could not be met
- `507 Insufficient Storage`: Free disk space fell below `Storage:DiskSpace:MinimumFreeBytes`

---

## Client Examples

### .NET (AWS SDK for S3)

```csharp
using Amazon.S3;
using Amazon.S3.Model;

var config = new AmazonS3Config
{
    ServiceURL = "http://localhost:8080",
    ForcePathStyle = true,
    AuthenticationRegion = "us-east-1"
};

using var s3 = new AmazonS3Client("YOUR_ACCESS_KEY", "YOUR_SECRET_KEY", config);

await s3.PutObjectAsync(new PutObjectRequest
{
    BucketName = "my-bucket",
    Key = "reports/summary.json",
    ContentBody = """{"status":"ok"}""",
    ContentType = "application/json"
});
```

### Python (`boto3`)

```python
import boto3
from botocore.config import Config

s3 = boto3.client(
    "s3",
    endpoint_url="http://localhost:8080",
    aws_access_key_id="YOUR_ACCESS_KEY",
    aws_secret_access_key="YOUR_SECRET_KEY",
    region_name="us-east-1",
    config=Config(signature_version="s3v4", s3={"addressing_style": "path"}),
)

s3.upload_file("local.bin", "my-bucket", "uploads/local.bin")
```
