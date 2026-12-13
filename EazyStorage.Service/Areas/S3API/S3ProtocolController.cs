using System.Globalization;
using System.Xml.Linq;
using EazyStorage.Infrastructure.Entities;
using BucketEntity = EazyStorage.Infrastructure.Entities.Bucket;
using EazyStorage.Service.Authentication;
using EazyStorage.Service.Configuration;
using EazyStorage.Service.Controllers;
using EazyStorage.Service.Core.Models;
using EazyStorage.Service.Operations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Areas.S3API;

[ApiController]
[AllowAnonymous]
[EnableRateLimiting(RateLimitPolicies.S3)]
[Route("/")]
public sealed partial class S3ProtocolController(
    Core.Interfaces.IObjectStorage objectStorage,
    IConfiguration configuration,
    Core.Interfaces.IClusterBlobRouter? blobRouter = null) : BaseController
{
    private Core.Interfaces.IClusterBlobRouter BlobRouter =>
        blobRouter ?? HttpContext?.RequestServices.GetService<Core.Interfaces.IClusterBlobRouter>()
        ?? new Core.Services.SingleNodeClusterBlobRouter(objectStorage);
    private static readonly XNamespace S3Namespace = "http://s3.amazonaws.com/doc/2006-03-01/";

    [HttpGet("/")]
    public async Task<IActionResult> ListBucketsOrPortal(CancellationToken cancellationToken)
    {
        if (!AwsSignatureV4.TryGetAccessKey(Request, out var accessKey, out _))
        {
            if (User.Identity?.IsAuthenticated == true)
                return Redirect("/Buckets");
            if (AcceptsHtml(Request))
                return LocalRedirect("/login?ReturnUrl=%2F");
            return S3Error("AccessDenied", "Access Denied.", StatusCodes.Status403Forbidden);
        }

        var apiKeyService = HttpContext.RequestServices.GetRequiredService<IApiKeyService>();
        var resolved = await apiKeyService.ResolveForS3Async(accessKey, cancellationToken);
        if (resolved.ApiKey is null)
        {
            var statusCode = resolved.ErrorCode == "InternalError"
                ? StatusCodes.Status500InternalServerError
                : StatusCodes.Status403Forbidden;
            return S3Error(resolved.ErrorCode ?? "AccessDenied", resolved.ErrorMessage ?? "Access Denied.", statusCode);
        }

        var sigResult = await VerifySignaturesAsync(resolved.ApiKey.AccessKey, resolved.ActiveSecrets, verifyBodyHashInline: true, cancellationToken);
        if (!sigResult.Succeeded)
            return MapSigV4Error(sigResult, null);

        var allBuckets = await Db.Buckets.AsNoTracking().OrderBy(x => x.Name).ToListAsync(cancellationToken);
        var authorized = allBuckets
            .Where(b => apiKeyService.HasBucketAccess(resolved.ApiKey, b.Name, ApiKeyPermission.ReadOnly))
            .Select(b => new XElement(S3Namespace + "Bucket",
                new XElement(S3Namespace + "Name", b.Name),
                new XElement(S3Namespace + "CreationDate", b.CreatedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture))))
            .ToList();

        ApiKeyActivity.MarkVerified(HttpContext, resolved.ApiKey.AccessKey, null);
        await apiKeyService.RecordUsageAsync(resolved.ApiKey.Id, cancellationToken);

        return S3Xml(new XDocument(new XElement(S3Namespace + "ListAllMyBucketsResult",
            new XElement(S3Namespace + "Owner",
                new XElement(S3Namespace + "ID", resolved.ApiKey.AccessKey),
                new XElement(S3Namespace + "DisplayName", resolved.ApiKey.Name)),
            new XElement(S3Namespace + "Buckets", authorized))), StatusCodes.Status200OK);
    }

    private static bool AcceptsHtml(HttpRequest request) =>
        request.GetTypedHeaders().Accept.Any(mediaType =>
            mediaType.MediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase)
            && mediaType.Quality != 0);

    [HttpOptions("{bucket}")]
    [HttpOptions("{bucket}/{**key}")]
    public async Task<IActionResult> CorsPreflight(string bucket, string? key, CancellationToken cancellationToken)
    {
        var origin = Request.Headers.Origin.FirstOrDefault();
        var method = Request.Headers["Access-Control-Request-Method"].FirstOrDefault();
        var requestedHeaders = Request.Headers["Access-Control-Request-Headers"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(origin) || string.IsNullOrWhiteSpace(method))
            return S3Error("InvalidRequest", "CORS preflight requires Origin and Access-Control-Request-Method headers.", StatusCodes.Status400BadRequest, bucket, key);

        var corsJson = await Db.Buckets.AsNoTracking()
            .Where(x => x.Name == bucket)
            .Select(x => x.CorsRulesJson)
            .SingleOrDefaultAsync(cancellationToken);
        var rules = BucketCorsEvaluator.Parse(corsJson);
        var matched = BucketCorsEvaluator.Match(rules, origin, method, requestedHeaders);
        if (matched is null)
            return S3Error("AccessDenied", "CORSResponse: This CORS request is not allowed.", StatusCodes.Status403Forbidden, bucket, key);

        BucketCorsEvaluator.ApplyHeaders(Response, matched, origin);
        return Ok();
    }

    [HttpHead("{bucket}")]
    public async Task<IActionResult> HeadBucket(string bucket, CancellationToken cancellationToken)
    {
        var authentication = await AuthenticateAsync(bucket, ApiKeyPermission.ReadOnly, cancellationToken);
        if (authentication.Error is not null) return authentication.Error;
        ApplyBucketCorsIfPresent(authentication.Bucket);
        return NoContent();
    }

    [HttpPut("{bucket}")]
    public async Task<IActionResult> CreateBucket(string bucket, CancellationToken cancellationToken)
    {
        var authentication = await AuthenticateAsync(bucket, ApiKeyPermission.FullAccess, cancellationToken);
        if (authentication.Error is not null) return authentication.Error;
        ApplyBucketCorsIfPresent(authentication.Bucket);
        return Ok();
    }

    [HttpDelete("{bucket}")]
    public async Task<IActionResult> DeleteBucket(string bucket, CancellationToken cancellationToken)
    {
        var authentication = await AuthenticateAsync(bucket, ApiKeyPermission.FullAccess, cancellationToken, allowAutoCreate: false);
        if (authentication.Error is not null) return authentication.Error;
        if (authentication.Bucket is not { } bucketEntity)
            return S3Error("NoSuchBucket", "The specified bucket does not exist.", StatusCodes.Status404NotFound, bucket);

        var hasObjects = await Db.Objects.IgnoreQueryFilters().AnyAsync(x => x.BucketId == bucketEntity.Id, cancellationToken);
        if (hasObjects)
            return S3Error("BucketNotEmpty", "The bucket you tried to delete is not empty.", StatusCodes.Status409Conflict, bucket);

        var tracked = await Db.Buckets.SingleOrDefaultAsync(x => x.Id == bucketEntity.Id, cancellationToken);
        if (tracked is not null)
        {
            Db.Buckets.Remove(tracked);
            await Db.SaveChangesAsync(cancellationToken);
            await AuditLogs.WriteAsync("ApiBucketDeleted", actor: authentication.AccessKey, bucketId: bucketEntity.Id, details: $"Name={bucket}", cancellationToken: cancellationToken);
        }

        return NoContent();
    }

    [HttpGet("{bucket}")]
    public async Task<IActionResult> ListObjects(string bucket, CancellationToken cancellationToken)
    {
        var authentication = await AuthenticateAsync(bucket, ApiKeyPermission.ReadOnly, cancellationToken);
        if (authentication.Error is not null) return authentication.Error;
        ApplyBucketCorsIfPresent(authentication.Bucket);

        if (Request.Query.ContainsKey("uploads"))
            return await ListMultipartUploadsAsync(bucket, cancellationToken);
        if (Request.Query.ContainsKey("versions"))
            return await ListObjectVersionsAsync(bucket, cancellationToken);

        var isV2 = Request.Query["list-type"] == "2";
        var prefix = Request.Query["prefix"].ToString();
        var delimiter = Request.Query["delimiter"].ToString();
        var maxKeys = int.TryParse(Request.Query["max-keys"], NumberStyles.None, CultureInfo.InvariantCulture, out var requestedMaxKeys)
            ? Math.Clamp(requestedMaxKeys, 0, 1_000)
            : 1_000;
        var startAfter = isV2
            ? (Request.Query.TryGetValue("continuation-token", out var ct) && !string.IsNullOrEmpty(ct.ToString())
                ? ct.ToString()
                : Request.Query["start-after"].ToString())
            : Request.Query["marker"].ToString();

        var bucketEntity = authentication.Bucket
            ?? await Db.Buckets.AsNoTracking().SingleOrDefaultAsync(x => x.Name == bucket, cancellationToken);
        if (bucketEntity is null)
            return S3Error("NoSuchBucket", "The specified bucket does not exist.", StatusCodes.Status404NotFound, bucket);

        var entries = new List<XElement>();
        var isTruncated = false;
        string? nextToken = null;

        if (maxKeys > 0)
        {
            if (string.IsNullOrEmpty(delimiter))
            {
                // Pure SQL-side bounded pagination when no delimiter collapsing is needed
                var query = Db.Objects.AsNoTracking()
                    .Include(x => x.CurrentVersion)
                    .Where(x => x.BucketId == bucketEntity.Id && x.CurrentVersionId != null);

                if (!string.IsNullOrEmpty(prefix))
                    query = query.Where(x => x.Key.StartsWith(prefix));
                if (!string.IsNullOrEmpty(startAfter))
                    query = query.Where(x => string.Compare(x.Key, startAfter) > 0);

                var page = await query
                    .OrderBy(x => x.Key)
                    .Take(maxKeys + 1)
                    .ToListAsync(cancellationToken);

                isTruncated = page.Count > maxKeys;
                if (isTruncated) page = page.Take(maxKeys).ToList();

                foreach (var item in page)
                {
                    if (item.CurrentVersion is not { } version) continue;
                    entries.Add(CreateContentsElement(item.Key, version));
                }

                if (isTruncated && page.Count > 0)
                    nextToken = page[^1].Key;
            }
            else
            {
                // Bounded SQL scan with delimiter prefix collapsing
                var cursor = startAfter;
                var seenPrefixes = new HashSet<string>(StringComparer.Ordinal);
                var collected = new List<(string Key, XElement Element)>(maxKeys + 1);

                while (collected.Count <= maxKeys)
                {
                    var query = Db.Objects.AsNoTracking()
                        .Include(x => x.CurrentVersion)
                        .Where(x => x.BucketId == bucketEntity.Id && x.CurrentVersionId != null);

                    if (!string.IsNullOrEmpty(prefix))
                        query = query.Where(x => x.Key.StartsWith(prefix));
                    if (!string.IsNullOrEmpty(cursor))
                        query = query.Where(x => string.Compare(x.Key, cursor) > 0);

                    var batch = await query
                        .OrderBy(x => x.Key)
                        .Take(500)
                        .ToListAsync(cancellationToken);

                    if (batch.Count == 0) break;

                    foreach (var item in batch)
                    {
                        cursor = item.Key;
                        var remainingKey = item.Key[prefix.Length..];
                        var delimiterIndex = remainingKey.IndexOf(delimiter, StringComparison.Ordinal);
                        if (delimiterIndex >= 0)
                        {
                            var commonPrefix = prefix + remainingKey[..(delimiterIndex + delimiter.Length)];
                            if ((string.IsNullOrEmpty(startAfter) || string.CompareOrdinal(commonPrefix, startAfter) > 0)
                                && seenPrefixes.Add(commonPrefix))
                            {
                                collected.Add((commonPrefix, new XElement(S3Namespace + "CommonPrefixes",
                                    new XElement(S3Namespace + "Prefix", commonPrefix))));
                                if (collected.Count > maxKeys) break;
                            }
                            continue;
                        }

                        if (item.CurrentVersion is not { } version) continue;
                        collected.Add((item.Key, CreateContentsElement(item.Key, version)));
                        if (collected.Count > maxKeys) break;
                    }

                    if (batch.Count < 500) break;
                }

                isTruncated = collected.Count > maxKeys;
                var page = collected.Take(maxKeys).ToList();
                entries.AddRange(page.Select(x => x.Element));
                if (isTruncated && page.Count > 0)
                    nextToken = page[^1].Key;
            }
        }

        var document = new XDocument(new XElement(S3Namespace + "ListBucketResult",
            new XElement(S3Namespace + "Name", bucket),
            new XElement(S3Namespace + "Prefix", prefix),
            isV2 ? new XElement(S3Namespace + "KeyCount", entries.Count.ToString(CultureInfo.InvariantCulture)) : null,
            new XElement(S3Namespace + "MaxKeys", maxKeys.ToString(CultureInfo.InvariantCulture)),
            new XElement(S3Namespace + "Delimiter", delimiter),
            isV2 ? null : new XElement(S3Namespace + "Marker", startAfter),
            new XElement(S3Namespace + "IsTruncated", isTruncated.ToString().ToLowerInvariant()),
            nextToken is null ? null : new XElement(S3Namespace + (isV2 ? "NextContinuationToken" : "NextMarker"), nextToken),
            entries));

        return S3Xml(document, StatusCodes.Status200OK);
    }

    [HttpPut("{bucket}/{**key}")]
    public async Task<IActionResult> PutObject(string bucket, string? key, CancellationToken cancellationToken)
    {
        var isTagging = Request.Query.ContainsKey("tagging");
        var isCopy = Request.Headers.ContainsKey("x-amz-copy-source");
        var isUploadPart = Request.Query.ContainsKey("uploadId") && Request.Query.ContainsKey("partNumber");
        var verifyBodyInline = isTagging || isCopy;

        var authentication = await AuthenticateAsync(bucket, ApiKeyPermission.ReadWrite, cancellationToken, verifyBodyHashInline: verifyBodyInline);
        if (authentication.Error is not null) return authentication.Error;
        if (authentication.AccessKey is not { } accessKey || authentication.ApiKey is not { } apiKey) return Unauthorized();
        ApplyBucketCorsIfPresent(authentication.Bucket);

        if (string.IsNullOrEmpty(key)) return S3Error("InvalidRequest", "An object key is required.", StatusCodes.Status400BadRequest, bucket);
        if (!EazyStorage.Infrastructure.Helper.ObjectKeyValidator.IsValid(key))
            return S3Error("InvalidArgument", "The specified key is not valid.", StatusCodes.Status400BadRequest, bucket);
        if (isTagging)
            return await HandleTagsAsync(bucket, key, accessKey, cancellationToken);
        if (isUploadPart)
            return await UploadPartAsync(bucket, key, Request.Query["uploadId"].ToString(), Request.Query["partNumber"].ToString(), authentication, cancellationToken);

        try
        {
            if (isCopy)
                return await CopyObjectAsync(bucket, key, accessKey, apiKey, cancellationToken);

            var maxSinglePutBytes = configuration.GetValue<long?>("Storage:MaximumUploadBytes");
            if (maxSinglePutBytes is > 0 && Request.ContentLength is long contentLength && contentLength > maxSinglePutBytes.Value)
                return S3Error("EntityTooLarge", $"Your proposed upload exceeds the maximum allowed object size ({maxSinglePutBytes.Value} bytes). Use multipart upload for larger files.", StatusCodes.Status400BadRequest, bucket, key);

            var httpMetadata = ReadHttpMetadata();
            var contentType = string.IsNullOrWhiteSpace(Request.ContentType) ? "application/octet-stream" : Request.ContentType;
            var payloadHash = Request.Headers["X-Amz-Content-Sha256"].ToString();
            var body = payloadHash.StartsWith("STREAMING-", StringComparison.Ordinal)
                ? await AwsChunkedDecoder.DecodeAsync(Request.Body, cancellationToken)
                : Request.Body;
            var result = await StorageService.PutAsync(
                bucket,
                key,
                contentType,
                body,
                cancellationToken,
                accessKey,
                httpMetadata,
                expectedSha256: authentication.DeferredExpectedSha256);

            await AuditLogs.WriteAsync(
                "ApiObjectUpload",
                actor: accessKey,
                bucketId: result.BucketId,
                objectId: result.Id,
                objectVersionId: result.CurrentVersionId,
                details: $"Key={key}; ContentLength={result.CurrentVersion?.Size.ToString(CultureInfo.InvariantCulture) ?? "unknown"}",
                cancellationToken: cancellationToken);

            if (result.CurrentVersion is { } version)
            {
                Response.Headers.ETag = $"\"{version.EffectiveETag}\"";
                Response.Headers["x-amz-version-id"] = version.Id.ToString("D");
                if (version.IsEncrypted)
                    Response.Headers["x-amz-server-side-encryption"] = "AES256";
            }
            return Ok();
        }
        catch (StorageContentHashMismatchException)
        {
            return S3Error("XAmzContentSHA256Mismatch", "The provided Content-SHA256 did not match what was computed.", StatusCodes.Status400BadRequest, bucket, key);
        }
        catch (ArgumentException exception)
        {
            return S3Error("InvalidArgument", exception.Message, StatusCodes.Status400BadRequest, bucket, key);
        }
        catch (KeyNotFoundException)
        {
            return S3Error("NoSuchBucket", "The specified bucket does not exist.", StatusCodes.Status404NotFound, bucket);
        }
        catch (StorageQuotaExceededException exception)
        {
            return S3Error("QuotaExceeded", exception.Message, StatusCodes.Status403Forbidden, bucket, key);
        }
        catch (StorageDiskSpaceException exception)
        {
            return S3Error("InsufficientStorage", exception.Message, StatusCodes.Status507InsufficientStorage, bucket, key);
        }
        catch (InsufficientReplicasException exception)
        {
            return S3Error("ServiceUnavailable", exception.Message, StatusCodes.Status503ServiceUnavailable, bucket, key);
        }
    }

    [HttpHead("{bucket}/{**key}")]
    public async Task<IActionResult> HeadObject(string bucket, string? key, CancellationToken cancellationToken)
    {
        var authentication = await AuthenticateAsync(bucket, ApiKeyPermission.ReadOnly, cancellationToken);
        if (authentication.Error is not null) return authentication.Error;
        ApplyBucketCorsIfPresent(authentication.Bucket);
        if (string.IsNullOrEmpty(key)) return S3Error("NoSuchKey", "The specified key does not exist.", StatusCodes.Status404NotFound, bucket, key);

        if (Request.Query.TryGetValue("versionId", out var versionId) && !string.IsNullOrWhiteSpace(versionId.ToString()))
            return await GetOrHeadObjectVersionAsync(bucket, key, versionId.ToString(), headOnly: true, cancellationToken);

        var metadata = await StorageService.GetAsync(bucket, key, cancellationToken);
        if (metadata?.CurrentVersion is not { } version)
            return S3Error("NoSuchKey", "The specified key does not exist.", StatusCodes.Status404NotFound, bucket, key);

        SetObjectHeaders(version);
        return Ok();
    }

    [HttpGet("{bucket}/{**key}")]
    public async Task<IActionResult> GetObject(string bucket, string? key, CancellationToken cancellationToken)
    {
        var authentication = await AuthenticateAsync(bucket, ApiKeyPermission.ReadOnly, cancellationToken);
        if (authentication.Error is not null) return authentication.Error;
        ApplyBucketCorsIfPresent(authentication.Bucket);
        if (string.IsNullOrEmpty(key)) return S3Error("NoSuchKey", "The specified key does not exist.", StatusCodes.Status404NotFound, bucket, key);
        if (Request.Query.ContainsKey("tagging"))
            return await HandleTagsAsync(bucket, key, authentication.AccessKey!, cancellationToken);
        if (Request.Query.TryGetValue("uploadId", out var uploadId) && !string.IsNullOrWhiteSpace(uploadId.ToString()))
            return await ListPartsAsync(bucket, key, uploadId.ToString(), cancellationToken);
        if (Request.Query.TryGetValue("versionId", out var versionId) && !string.IsNullOrWhiteSpace(versionId.ToString()))
            return await GetOrHeadObjectVersionAsync(bucket, key, versionId.ToString(), headOnly: false, cancellationToken);

        var metadata = await StorageService.GetAsync(bucket, key, cancellationToken);
        if (metadata?.CurrentVersion is not { } version)
            return S3Error("NoSuchKey", "The specified key does not exist.", StatusCodes.Status404NotFound, bucket, key);

        var stream = await BlobRouter.OpenReadAsync(version, cancellationToken);
        if (stream is null) return S3Error("NoSuchKey", "The specified key does not exist.", StatusCodes.Status404NotFound, bucket, key);

        SetObjectHeaders(version);
        return File(stream, version.ContentType, enableRangeProcessing: true);
    }

    [HttpDelete("{bucket}/{**key}")]
    public async Task<IActionResult> DeleteObject(string bucket, string? key, CancellationToken cancellationToken)
    {
        var authentication = await AuthenticateAsync(bucket, ApiKeyPermission.ReadWrite, cancellationToken);
        if (authentication.Error is not null) return authentication.Error;
        if (authentication.AccessKey is not { } accessKey) return Unauthorized();
        ApplyBucketCorsIfPresent(authentication.Bucket);
        if (string.IsNullOrEmpty(key)) return S3Error("InvalidRequest", "An object key is required.", StatusCodes.Status400BadRequest, bucket);
        if (Request.Query.ContainsKey("tagging"))
            return await HandleTagsAsync(bucket, key, accessKey, cancellationToken);
        if (Request.Query.TryGetValue("uploadId", out var uploadId) && !string.IsNullOrWhiteSpace(uploadId.ToString()))
            return await AbortMultipartUploadAsync(bucket, key, uploadId.ToString(), accessKey, cancellationToken);
        if (Request.Query.TryGetValue("versionId", out var versionId) && !string.IsNullOrWhiteSpace(versionId.ToString()))
            return await DeleteObjectVersionAsync(bucket, key, versionId.ToString(), accessKey, cancellationToken);

        try
        {
            await StorageService.DeleteAsync(bucket, key, cancellationToken, accessKey);
        }
        catch (StorageObjectProtectedException exception)
        {
            return S3Error("AccessDenied", exception.Message, StatusCodes.Status403Forbidden, bucket, key);
        }
        return NoContent();
    }

    private async Task<AuthenticationResult> AuthenticateAsync(
        string bucket,
        ApiKeyPermission requiredPermission,
        CancellationToken cancellationToken,
        bool verifyBodyHashInline = true,
        bool allowAutoCreate = true)
    {
        if (!AwsSignatureV4.TryGetAccessKey(Request, out var accessKey, out _))
            return new(null, null, null, null, S3Error("AccessDenied", "AWS Signature Version 4 credentials are required.", StatusCodes.Status403Forbidden, bucket));

        var apiKeyService = HttpContext.RequestServices.GetRequiredService<IApiKeyService>();
        var resolved = await apiKeyService.ResolveForS3Async(accessKey, cancellationToken);
        if (resolved.ApiKey is null)
        {
            var statusCode = resolved.ErrorCode == "InternalError"
                ? StatusCodes.Status500InternalServerError
                : StatusCodes.Status403Forbidden;
            return new(null, null, null, null, S3Error(resolved.ErrorCode ?? "AccessDenied", resolved.ErrorMessage ?? "Access Denied.", statusCode, bucket));
        }

        var sigResult = await VerifySignaturesAsync(resolved.ApiKey.AccessKey, resolved.ActiveSecrets, verifyBodyHashInline, cancellationToken);
        if (!sigResult.Succeeded)
            return new(null, null, null, null, MapSigV4Error(sigResult, bucket));

        var bucketName = bucket.Trim();
        if (bucketName.Length is 0 or > 63)
            return new(null, null, null, null, S3Error("InvalidBucketName", "The specified bucket is not valid.", StatusCodes.Status400BadRequest, bucket));

        if (!apiKeyService.HasBucketAccess(resolved.ApiKey, bucketName, requiredPermission))
            return new(null, null, null, null, S3Error("AccessDenied", "Access Denied.", StatusCodes.Status403Forbidden, bucketName));

        BucketEntity? bucketEntity;
        if (allowAutoCreate && apiKeyService.CanCreateBuckets(resolved.ApiKey))
        {
            bucketEntity = await EnsureBucketExistsAsync(bucketName, cancellationToken);
        }
        else
        {
            bucketEntity = await Db.Buckets.AsNoTracking().SingleOrDefaultAsync(x => x.Name == bucketName, cancellationToken);
            if (bucketEntity is null)
                return new(null, null, null, null, S3Error("NoSuchBucket", "The specified bucket does not exist.", StatusCodes.Status404NotFound, bucketName));
        }

        ApiKeyActivity.MarkVerified(HttpContext, resolved.ApiKey.AccessKey, bucketEntity.Id);
        await apiKeyService.RecordUsageAsync(resolved.ApiKey.Id, cancellationToken);
        return new(resolved.ApiKey.AccessKey, resolved.ApiKey, bucketEntity, sigResult.DeferredExpectedSha256, null);
    }

    private async Task<SigV4VerificationResult> VerifySignaturesAsync(
        string accessKey,
        IReadOnlyList<string> activeSecrets,
        bool verifyBodyHashInline,
        CancellationToken cancellationToken)
    {
        var region = configuration["S3:SigningRegion"] ?? "us-east-1";
        var service = configuration["S3:ServiceName"] ?? "s3";
        SigV4VerificationResult last = new(false, SigV4FailureReason.SignatureMismatch);

        foreach (var candidateSecret in activeSecrets)
        {
            last = await AwsSignatureV4.VerifyDetailedAsync(
                Request,
                accessKey,
                candidateSecret,
                region,
                service,
                verifyBodyHashInline: verifyBodyHashInline,
                cancellationToken: cancellationToken);
            if (last.Succeeded) return last;
            if (last.FailureReason is SigV4FailureReason.TimeSkewed or SigV4FailureReason.Expired or SigV4FailureReason.PayloadHashMismatch)
                return last;
        }

        return last;
    }

    private IActionResult MapSigV4Error(SigV4VerificationResult result, string? bucket) => result.FailureReason switch
    {
        SigV4FailureReason.TimeSkewed => S3Error("RequestTimeTooSkewed", "The difference between the request time and the current time is too large.", StatusCodes.Status403Forbidden, bucket),
        SigV4FailureReason.Expired => S3Error("AccessDenied", "Request has expired.", StatusCodes.Status403Forbidden, bucket),
        SigV4FailureReason.PayloadHashMismatch => S3Error("XAmzContentSHA256Mismatch", "The provided Content-SHA256 did not match what was computed.", StatusCodes.Status400BadRequest, bucket),
        _ => S3Error("SignatureDoesNotMatch", "The request signature we calculated does not match the signature you provided.", StatusCodes.Status403Forbidden, bucket)
    };

    private void ApplyBucketCorsIfPresent(BucketEntity? bucket)
    {
        if (bucket is null || string.IsNullOrWhiteSpace(bucket.CorsRulesJson)) return;
        var origin = Request.Headers.Origin.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(origin)) return;
        var rules = BucketCorsEvaluator.Parse(bucket.CorsRulesJson);
        var matched = BucketCorsEvaluator.Match(rules, origin, Request.Method);
        if (matched is not null)
            BucketCorsEvaluator.ApplyHeaders(Response, matched, origin);
    }

    private static XElement CreateContentsElement(string key, ObjectVersion version) =>
        new(S3Namespace + "Contents",
            new XElement(S3Namespace + "Key", key),
            new XElement(S3Namespace + "LastModified", version.CreatedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)),
            new XElement(S3Namespace + "ETag", $"\"{version.EffectiveETag}\""),
            new XElement(S3Namespace + "Size", version.Size.ToString(CultureInfo.InvariantCulture)),
            new XElement(S3Namespace + "StorageClass", "STANDARD"));

    private async Task<BucketEntity> EnsureBucketExistsAsync(string bucketName, CancellationToken cancellationToken)
    {
        var existing = await Db.Buckets.SingleOrDefaultAsync(x => x.Name == bucketName, cancellationToken);
        if (existing is not null) return existing;

        var created = new BucketEntity { Id = Guid.NewGuid(), Name = bucketName };
        Db.Buckets.Add(created);
        try
        {
            await Db.SaveChangesAsync(cancellationToken);
            return created;
        }
        catch (DbUpdateException)
        {
            Db.Entry(created).State = EntityState.Detached;
            return await Db.Buckets.SingleAsync(x => x.Name == bucketName, cancellationToken);
        }
    }

    private void SetObjectHeaders(ObjectVersion version)
    {
        Response.Headers.ETag = $"\"{version.EffectiveETag}\"";
        Response.Headers.LastModified = version.CreatedUtc.ToUniversalTime().ToString("R", CultureInfo.InvariantCulture);
        Response.ContentLength = version.Size;
        Response.ContentType = version.ContentType;
        Response.Headers["x-amz-version-id"] = version.Id.ToString("D");
        if (version.IsEncrypted)
            Response.Headers["x-amz-server-side-encryption"] = "AES256";
        if (version.ContentDisposition is not null) Response.Headers.ContentDisposition = version.ContentDisposition;
        if (version.CacheControl is not null) Response.Headers.CacheControl = version.CacheControl;
        foreach (var (name, value) in ObjectHttpMetadata.From(version.UserMetadataJson, null, null).UserMetadata)
            Response.Headers["x-amz-meta-" + name] = value;
    }

    private static IActionResult S3Xml(XDocument document, int statusCode) =>
        new ContentResult
        {
            Content = document.Declaration is null ? document.ToString(SaveOptions.DisableFormatting) : document.Declaration + document.ToString(SaveOptions.DisableFormatting),
            ContentType = "application/xml",
            StatusCode = statusCode
        };

    private static IActionResult S3Error(string code, string message, int statusCode, string? bucket = null, string? key = null) =>
        S3Xml(new XDocument(new XElement(S3Namespace + "Error",
            new XElement(S3Namespace + "Code", code),
            new XElement(S3Namespace + "Message", message),
            bucket is null ? null : new XElement(S3Namespace + "BucketName", bucket),
            key is null ? null : new XElement(S3Namespace + "Key", key))), statusCode);

    private sealed record AuthenticationResult(
        string? AccessKey,
        ApiKey? ApiKey,
        BucketEntity? Bucket,
        string? DeferredExpectedSha256,
        IActionResult? Error);
}
