using System.Globalization;
using System.Xml.Linq;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Authentication;
using EazyStorage.Service.Core.Models;
using Microsoft.AspNetCore.Mvc;

namespace EazyStorage.Service.Areas.S3API;

public sealed partial class S3ProtocolController
{
    private ObjectHttpMetadata ReadHttpMetadata()
    {
        var metadata = new ObjectHttpMetadata
        {
            ContentDisposition = Request.Headers.ContentDisposition.FirstOrDefault(),
            CacheControl = Request.Headers.CacheControl.FirstOrDefault(),
            UserMetadata = Request.Headers.Where(x => x.Key.StartsWith("x-amz-meta-", StringComparison.OrdinalIgnoreCase))
                .ToDictionary(x => x.Key[11..].ToLowerInvariant(), x => x.Value.ToString())
        };
        metadata.Validate();
        return metadata;
    }

    private async Task<IActionResult> CopyObjectAsync(string bucket, string key, string accessKey, ApiKey apiKey, CancellationToken cancellationToken)
    {
        var raw = Request.Headers["x-amz-copy-source"].ToString();
        if (raw.Contains('?') || Request.Query.ContainsKey("uploadId"))
            return S3Error("NotImplemented", "Version-specific and multipart copies are not supported.", 501, bucket, key);
        string source;
        try { source = Uri.UnescapeDataString(raw).TrimStart('/'); }
        catch (UriFormatException) { return S3Error("InvalidArgument", "Invalid copy source.", 400, bucket, key); }
        var separator = source.IndexOf('/');
        if (separator <= 0 || separator == source.Length - 1)
            return S3Error("InvalidArgument", "Copy source must contain a bucket and object key.", 400, bucket, key);
        var sourceBucket = source[..separator];
        var sourceKey = source[(separator + 1)..];
        var apiKeyService = HttpContext.RequestServices.GetRequiredService<IApiKeyService>();
        if (!apiKeyService.HasBucketAccess(apiKey, sourceBucket, ApiKeyPermission.ReadOnly))
            return S3Error("AccessDenied", "Access Denied.", StatusCodes.Status403Forbidden, sourceBucket, sourceKey);
        var directive = Request.Headers["x-amz-metadata-directive"].FirstOrDefault() ?? "COPY";
        if (directive is not ("COPY" or "REPLACE"))
            return S3Error("InvalidArgument", "Metadata directive must be COPY or REPLACE.", 400, bucket, key);
        if (bucket == sourceBucket && key == sourceKey && directive == "COPY")
            return S3Error("InvalidRequest", "A self-copy must replace metadata.", 400, bucket, key);
        var original = await StorageService.GetAsync(sourceBucket, sourceKey, cancellationToken);
        if (original?.CurrentVersion is not { } version)
            return S3Error("NoSuchKey", "The source object does not exist.", 404, sourceBucket, sourceKey);
        var etag = $"\"{version.Md5Hash}\"";
        if (Request.Headers.TryGetValue("x-amz-copy-source-if-match", out var match) && match != etag
            || Request.Headers.TryGetValue("x-amz-copy-source-if-none-match", out var noneMatch) && noneMatch == etag)
            return S3Error("PreconditionFailed", "The copy source condition was not met.", 412, bucket, key);
        if (Request.Headers.ContainsKey("x-amz-copy-source-if-modified-since") || Request.Headers.ContainsKey("x-amz-copy-source-if-unmodified-since"))
            return S3Error("NotImplemented", "Date-based copy conditions are not supported.", 501, bucket, key);
        await using var stream = await BlobRouter.OpenReadAsync(version, cancellationToken);
        if (stream is null) return S3Error("NoSuchKey", "The source content is unavailable.", 404, sourceBucket, sourceKey);
        var metadata = directive == "COPY"
            ? ObjectHttpMetadata.From(version.UserMetadataJson, version.ContentDisposition, version.CacheControl) : ReadHttpMetadata();
        var result = await StorageService.PutAsync(bucket, key,
            directive == "COPY" ? version.ContentType : Request.ContentType ?? "application/octet-stream",
            stream, cancellationToken, accessKey, metadata);
        await AuditLogs.WriteAsync("ApiObjectCopy", actor: accessKey, bucketId: result.BucketId,
            objectId: result.Id, objectVersionId: result.CurrentVersionId, details: $"Source={source}; Key={key}; MetadataDirective={directive}", cancellationToken: cancellationToken);
        return S3Xml(new XDocument(new XElement(S3Namespace + "CopyObjectResult",
            new XElement(S3Namespace + "LastModified", result.CurrentVersion!.CreatedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)),
            new XElement(S3Namespace + "ETag", $"\"{result.CurrentVersion.Md5Hash}\""))), 200);
    }
}
