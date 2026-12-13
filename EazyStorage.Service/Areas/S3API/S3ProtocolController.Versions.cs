using System.Globalization;
using System.Xml.Linq;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Infrastructure.Helper;
using EazyStorage.Service.Core.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Areas.S3API;

public sealed partial class S3ProtocolController
{
    private async Task<IActionResult> ListObjectVersionsAsync(string bucket, CancellationToken cancellationToken)
    {
        var prefix = Request.Query["prefix"].ToString();
        var maxKeys = int.TryParse(Request.Query["max-keys"], NumberStyles.None, CultureInfo.InvariantCulture, out var requested)
            ? Math.Clamp(requested, 1, 1_000)
            : 1_000;
        var keyMarker = Request.Query["key-marker"].ToString();

        var bucketEntity = await Db.Buckets.AsNoTracking().SingleOrDefaultAsync(x => x.Name == bucket, cancellationToken);
        if (bucketEntity is null)
            return S3Error("NoSuchBucket", "The specified bucket does not exist.", StatusCodes.Status404NotFound, bucket);

        var query = Db.Objects.IgnoreQueryFilters()
            .AsNoTracking()
            .Include(x => x.Versions.Where(v => v.PurgePendingUtc == null))
            .Where(x => x.BucketId == bucketEntity.Id);

        if (!string.IsNullOrEmpty(prefix))
            query = query.Where(x => x.Key.StartsWith(prefix));
        if (!string.IsNullOrEmpty(keyMarker))
            query = query.Where(x => string.Compare(x.Key, keyMarker) > 0);

        var objects = await query.OrderBy(x => x.Key).Take(maxKeys + 1).ToListAsync(cancellationToken);
        var isTruncated = objects.Count > maxKeys;
        if (isTruncated) objects = objects.Take(maxKeys).ToList();

        var entries = new List<XElement>();
        foreach (var item in objects)
        {
            if (item.DeletedUtc is { } deletedUtc)
            {
                entries.Add(new XElement(S3Namespace + "DeleteMarker",
                    new XElement(S3Namespace + "Key", item.Key),
                    new XElement(S3Namespace + "VersionId", "delete-marker"),
                    new XElement(S3Namespace + "IsLatest", "true"),
                    new XElement(S3Namespace + "LastModified", deletedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture))));
            }

            foreach (var version in item.Versions.OrderByDescending(v => v.CreatedUtc))
            {
                var isLatest = item.DeletedUtc is null && version.Id == item.CurrentVersionId;
                entries.Add(new XElement(S3Namespace + "Version",
                    new XElement(S3Namespace + "Key", item.Key),
                    new XElement(S3Namespace + "VersionId", version.Id.ToString("D")),
                    new XElement(S3Namespace + "IsLatest", isLatest.ToString().ToLowerInvariant()),
                    new XElement(S3Namespace + "LastModified", version.CreatedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)),
                    new XElement(S3Namespace + "ETag", $"\"{version.EffectiveETag}\""),
                    new XElement(S3Namespace + "Size", version.Size.ToString(CultureInfo.InvariantCulture)),
                    new XElement(S3Namespace + "StorageClass", "STANDARD")));
            }
        }

        var nextKeyMarker = isTruncated && objects.Count > 0 ? objects[^1].Key : null;
        return S3Xml(new XDocument(new XElement(S3Namespace + "ListVersionsResult",
            new XElement(S3Namespace + "Name", bucket),
            new XElement(S3Namespace + "Prefix", prefix),
            new XElement(S3Namespace + "KeyMarker", keyMarker),
            new XElement(S3Namespace + "MaxKeys", maxKeys.ToString(CultureInfo.InvariantCulture)),
            new XElement(S3Namespace + "IsTruncated", isTruncated.ToString().ToLowerInvariant()),
            nextKeyMarker is null ? null : new XElement(S3Namespace + "NextKeyMarker", nextKeyMarker),
            entries)), StatusCodes.Status200OK);
    }

    private async Task<IActionResult> GetOrHeadObjectVersionAsync(
        string bucket,
        string key,
        string versionIdText,
        bool headOnly,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(versionIdText, out var versionId))
            return S3Error("NoSuchVersion", "The specified version does not exist.", StatusCodes.Status404NotFound, bucket, key);

        var version = await StorageService.GetVersionAsync(bucket, key, versionId, cancellationToken);
        if (version is null)
            return S3Error("NoSuchVersion", "The specified version does not exist.", StatusCodes.Status404NotFound, bucket, key);

        SetObjectHeaders(version);
        if (headOnly) return Ok();

        var stream = await BlobRouter.OpenReadAsync(version, cancellationToken);
        if (stream is null)
            return S3Error("NoSuchVersion", "The specified version content is unavailable.", StatusCodes.Status404NotFound, bucket, key);

        return File(stream, version.ContentType, enableRangeProcessing: true);
    }

    private async Task<IActionResult> DeleteObjectVersionAsync(
        string bucket,
        string key,
        string versionIdText,
        string accessKey,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(versionIdText, out var versionId))
            return S3Error("NoSuchVersion", "The specified version does not exist.", StatusCodes.Status404NotFound, bucket, key);

        var keyHash = ObjectHash.ComputeNormalized(key);
        var storedObject = await Db.Objects
            .Include(x => x.Versions)
            .SingleOrDefaultAsync(x => x.Bucket!.Name == bucket && x.KeyHash == keyHash, cancellationToken);
        if (storedObject is null)
            return NoContent();

        if (storedObject.IsActivelyProtected())
            return S3Error("AccessDenied", "Object is protected or under active WORM lock.", StatusCodes.Status403Forbidden, bucket, key);

        var version = storedObject.Versions.SingleOrDefault(x => x.Id == versionId);
        if (version is null)
            return NoContent();

        if (storedObject.CurrentVersionId == versionId)
        {
            var previous = storedObject.Versions
                .Where(x => x.Id != versionId && x.PurgePendingUtc == null)
                .OrderByDescending(x => x.CreatedUtc)
                .FirstOrDefault();

            if (previous is null)
            {
                try
                {
                    await StorageService.DeleteAsync(bucket, key, cancellationToken, accessKey);
                }
                catch (StorageObjectProtectedException ex)
                {
                    return S3Error("AccessDenied", ex.Message, StatusCodes.Status403Forbidden, bucket, key);
                }
            }
            else
            {
                storedObject.CurrentVersionId = previous.Id;
                version.PurgePendingUtc = DateTime.UtcNow;
                await Db.SaveChangesAsync(cancellationToken);
            }
        }
        else
        {
            version.PurgePendingUtc = DateTime.UtcNow;
            await Db.SaveChangesAsync(cancellationToken);
        }

        Response.Headers["x-amz-version-id"] = versionId.ToString("D");
        await AuditLogs.WriteAsync(
            "ApiObjectVersionDeleted",
            actor: accessKey,
            bucketId: storedObject.BucketId,
            objectId: storedObject.Id,
            objectVersionId: versionId,
            details: $"Key={key}",
            cancellationToken: cancellationToken);
        return NoContent();
    }
}
