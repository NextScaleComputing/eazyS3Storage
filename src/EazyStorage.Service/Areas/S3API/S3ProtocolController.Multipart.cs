using System.Globalization;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Infrastructure.Helper;
using EazyStorage.Service.Core.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Areas.S3API;

public sealed partial class S3ProtocolController
{
    private const int DefaultMultipartExpiryDays = 7;

    [HttpPost("{bucket}/{**key}")]
    public async Task<IActionResult> PostObject(string bucket, string? key, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(key) || !ObjectKeyValidator.IsValid(key))
            return S3Error("InvalidArgument", "The specified key is not valid.", StatusCodes.Status400BadRequest, bucket, key);

        if (Request.Query.ContainsKey("uploads"))
            return await InitiateMultipartUploadAsync(bucket, key, cancellationToken);

        if (Request.Query.TryGetValue("uploadId", out var uploadIdValues) && !string.IsNullOrWhiteSpace(uploadIdValues.ToString()))
            return await CompleteMultipartUploadAsync(bucket, key, uploadIdValues.ToString(), cancellationToken);

        return S3Error("NotImplemented", "This object POST operation is not supported.", StatusCodes.Status501NotImplemented, bucket, key);
    }

    private async Task<IActionResult> InitiateMultipartUploadAsync(string bucket, string key, CancellationToken cancellationToken)
    {
        var authentication = await AuthenticateAsync(bucket, ApiKeyPermission.ReadWrite, cancellationToken);
        if (authentication.Error is not null) return authentication.Error;

        var bucketEntity = await Db.Buckets.AsNoTracking().SingleOrDefaultAsync(x => x.Name == bucket, cancellationToken);
        if (bucketEntity is null)
            return S3Error("NoSuchBucket", "The specified bucket does not exist.", StatusCodes.Status404NotFound, bucket);

        ObjectHttpMetadata httpMetadata;
        try { httpMetadata = ReadHttpMetadata(); }
        catch (ArgumentException ex) { return S3Error("InvalidArgument", ex.Message, StatusCodes.Status400BadRequest, bucket, key); }

        var expiryDays = Math.Clamp(configuration.GetValue<int?>("Storage:Multipart:ExpiryDays") ?? DefaultMultipartExpiryDays, 1, 90);
        var now = DateTime.UtcNow;
        var upload = new MultipartUpload
        {
            Id = Guid.NewGuid(),
            BucketId = bucketEntity.Id,
            Key = key,
            ContentType = string.IsNullOrWhiteSpace(Request.ContentType) ? "application/octet-stream" : Request.ContentType,
            ContentDisposition = httpMetadata.ContentDisposition,
            CacheControl = httpMetadata.CacheControl,
            UserMetadataJson = httpMetadata.ToJson(),
            SourceAccessKey = authentication.AccessKey,
            CreatedUtc = now,
            ExpiresUtc = now.AddDays(expiryDays)
        };
        Db.MultipartUploads.Add(upload);
        await Db.SaveChangesAsync(cancellationToken);

        await AuditLogs.WriteAsync(
            "ApiMultipartInitiated",
            actor: authentication.AccessKey,
            bucketId: bucketEntity.Id,
            details: $"Key={key}; UploadId={upload.Id:N}",
            cancellationToken: cancellationToken);

        return S3Xml(new XDocument(new XElement(S3Namespace + "InitiateMultipartUploadResult",
            new XElement(S3Namespace + "Bucket", bucket),
            new XElement(S3Namespace + "Key", key),
            new XElement(S3Namespace + "UploadId", upload.Id.ToString("N")))), StatusCodes.Status200OK);
    }

    private async Task<IActionResult> UploadPartAsync(
        string bucket,
        string key,
        string uploadIdText,
        string partNumberText,
        AuthenticationResult authentication,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParseExact(uploadIdText, "N", out var uploadId) && !Guid.TryParse(uploadIdText, out uploadId))
            return S3Error("NoSuchUpload", "The specified multipart upload does not exist.", StatusCodes.Status404NotFound, bucket, key);

        if (!int.TryParse(partNumberText, NumberStyles.None, CultureInfo.InvariantCulture, out var partNumber)
            || partNumber is < 1 or > 10_000)
            return S3Error("InvalidArgument", "Part number must be an integer between 1 and 10000.", StatusCodes.Status400BadRequest, bucket, key);

        var upload = await Db.MultipartUploads
            .Include(x => x.Bucket)
            .SingleOrDefaultAsync(x => x.Id == uploadId && x.Bucket!.Name == bucket && x.Key == key, cancellationToken);
        if (upload is null)
            return S3Error("NoSuchUpload", "The specified multipart upload does not exist.", StatusCodes.Status404NotFound, bucket, key);

        var maxPartBytes = configuration.GetValue<long?>("Storage:Multipart:MaxPartBytes") ?? 512L * 1024 * 1024;
        if (Request.ContentLength is long contentLength && contentLength > maxPartBytes)
            return S3Error("EntityTooLarge", $"Part size exceeds maximum allowed {maxPartBytes} bytes.", StatusCodes.Status400BadRequest, bucket, key);

        var payloadHash = Request.Headers["X-Amz-Content-Sha256"].ToString();
        var body = payloadHash.StartsWith("STREAMING-", StringComparison.Ordinal)
            ? await AwsChunkedDecoder.DecodeAsync(Request.Body, cancellationToken)
            : Request.Body;

        var partPath = Path.Combine("Buckets", upload.BucketId.ToString("N"), ".multipart", upload.Id.ToString("N"), partNumber.ToString(CultureInfo.InvariantCulture));
        var stored = await objectStorage.WriteAsync(partPath, body, cancellationToken);
        if (!string.IsNullOrWhiteSpace(authentication.DeferredExpectedSha256)
            && !string.Equals(stored.ETag, authentication.DeferredExpectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            await objectStorage.DeleteAsync(partPath, CancellationToken.None);
            return S3Error("XAmzContentSHA256Mismatch", "The provided Content-SHA256 did not match what was computed.", StatusCodes.Status400BadRequest, bucket, key);
        }

        if (stored.Length > maxPartBytes)
        {
            await objectStorage.DeleteAsync(partPath, CancellationToken.None);
            return S3Error("EntityTooLarge", $"Part size exceeds maximum allowed {maxPartBytes} bytes.", StatusCodes.Status400BadRequest, bucket, key);
        }

        var localNodeId = BlobRouter.LocalNodeId;
        var existingPart = await Db.MultipartUploadParts
            .SingleOrDefaultAsync(x => x.MultipartUploadId == upload.Id && x.PartNumber == partNumber, cancellationToken);
        if (existingPart is null)
        {
            Db.MultipartUploadParts.Add(new MultipartUploadPart
            {
                Id = Guid.NewGuid(),
                MultipartUploadId = upload.Id,
                PartNumber = partNumber,
                Size = stored.Length,
                Md5Hash = stored.Md5,
                NodeId = localNodeId,
                PhysicalPath = partPath,
                UploadedUtc = DateTime.UtcNow
            });
        }
        else
        {
            existingPart.Size = stored.Length;
            existingPart.Md5Hash = stored.Md5;
            existingPart.NodeId = localNodeId;
            existingPart.PhysicalPath = partPath;
            existingPart.UploadedUtc = DateTime.UtcNow;
        }

        await Db.SaveChangesAsync(cancellationToken);
        Response.Headers.ETag = $"\"{stored.Md5}\"";
        return Ok();
    }

    private async Task<IActionResult> CompleteMultipartUploadAsync(
        string bucket,
        string key,
        string uploadIdText,
        CancellationToken cancellationToken)
    {
        var authentication = await AuthenticateAsync(bucket, ApiKeyPermission.ReadWrite, cancellationToken);
        if (authentication.Error is not null) return authentication.Error;

        if (!Guid.TryParseExact(uploadIdText, "N", out var uploadId) && !Guid.TryParse(uploadIdText, out uploadId))
            return S3Error("NoSuchUpload", "The specified multipart upload does not exist.", StatusCodes.Status404NotFound, bucket, key);

        var upload = await Db.MultipartUploads
            .Include(x => x.Bucket)
            .Include(x => x.Parts)
            .SingleOrDefaultAsync(x => x.Id == uploadId && x.Bucket!.Name == bucket && x.Key == key, cancellationToken);
        if (upload is null)
            return S3Error("NoSuchUpload", "The specified multipart upload does not exist.", StatusCodes.Status404NotFound, bucket, key);

        XDocument document;
        try
        {
            var payloadHash = Request.Headers["X-Amz-Content-Sha256"].ToString();
            var body = payloadHash.StartsWith("STREAMING-", StringComparison.Ordinal)
                ? await AwsChunkedDecoder.DecodeAsync(Request.Body, cancellationToken)
                : Request.Body;
            using var reader = XmlReader.Create(body, new XmlReaderSettings
            {
                Async = true,
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = 4 * 1024 * 1024
            });
            document = await XDocument.LoadAsync(reader, LoadOptions.None, cancellationToken);
        }
        catch (XmlException)
        {
            return S3Error("MalformedXML", "The XML you provided was not well-formed.", StatusCodes.Status400BadRequest, bucket, key);
        }

        var root = document.Root;
        if (root is null || root.Name.LocalName != "CompleteMultipartUpload")
            return S3Error("MalformedXML", "Expected CompleteMultipartUpload XML.", StatusCodes.Status400BadRequest, bucket, key);

        var ns = root.Name.Namespace;
        var requestedParts = root.Elements(ns + "Part").ToList();
        if (requestedParts.Count == 0)
            return S3Error("MalformedXML", "At least one part is required.", StatusCodes.Status400BadRequest, bucket, key);

        var partLookup = upload.Parts.ToDictionary(x => x.PartNumber);
        var orderedParts = new List<MultipartUploadPart>(requestedParts.Count);
        var lastPartNumber = 0;
        long totalBytes = 0;
        var maxObjectBytes = configuration.GetValue<long?>("Storage:Multipart:MaxObjectBytes") ?? 5L * 1024 * 1024 * 1024;

        foreach (var element in requestedParts)
        {
            if (!int.TryParse(element.Element(ns + "PartNumber")?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var partNum))
                return S3Error("InvalidPart", "Invalid part number.", StatusCodes.Status400BadRequest, bucket, key);
            if (partNum <= lastPartNumber)
                return S3Error("InvalidPartOrder", "The list of parts was not in ascending order.", StatusCodes.Status400BadRequest, bucket, key);
            lastPartNumber = partNum;

            if (!partLookup.TryGetValue(partNum, out var storedPart))
                return S3Error("InvalidPart", $"Part {partNum} was not uploaded.", StatusCodes.Status400BadRequest, bucket, key);

            var rawEtag = element.Element(ns + "ETag")?.Value?.Trim().Trim('"') ?? string.Empty;
            if (!string.Equals(rawEtag, storedPart.Md5Hash, StringComparison.OrdinalIgnoreCase))
                return S3Error("InvalidPart", $"ETag mismatch for part {partNum}.", StatusCodes.Status400BadRequest, bucket, key);

            totalBytes += storedPart.Size;
            if (totalBytes > maxObjectBytes)
                return S3Error("EntityTooLarge", $"Assembled object exceeds maximum allowed {maxObjectBytes} bytes.", StatusCodes.Status400BadRequest, bucket, key);

            orderedParts.Add(storedPart);
        }

        // Standard S3 composite ETag: MD5(concat(binary part MD5s)) + "-" + partCount
        using var md5Concat = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        foreach (var part in orderedParts)
            md5Concat.AppendData(Convert.FromHexString(part.Md5Hash));
        var compositeETag = $"{Convert.ToHexString(md5Concat.GetHashAndReset()).ToLowerInvariant()}-{orderedParts.Count}";

        var httpMetadata = ObjectHttpMetadata.From(upload.UserMetadataJson, upload.ContentDisposition, upload.CacheControl);

        StoredObject result;
        try
        {
            var partLocations = orderedParts.Select(x => (x.NodeId, x.PhysicalPath)).ToList();
            await using var combinedStream = new ConcatenatedPartStream(BlobRouter, partLocations);
            result = await StorageService.PutAsync(
                bucket,
                key,
                upload.ContentType,
                combinedStream,
                cancellationToken,
                authentication.AccessKey,
                httpMetadata,
                compositeETag: compositeETag);
        }
        catch (StorageQuotaExceededException ex)
        {
            return S3Error("QuotaExceeded", ex.Message, StatusCodes.Status403Forbidden, bucket, key);
        }
        catch (StorageDiskSpaceException ex)
        {
            return S3Error("InsufficientStorage", ex.Message, StatusCodes.Status507InsufficientStorage, bucket, key);
        }
        catch (InsufficientReplicasException ex)
        {
            return S3Error("ServiceUnavailable", ex.Message, StatusCodes.Status503ServiceUnavailable, bucket, key);
        }

        var partsToDelete = upload.Parts.Select(x => (x.NodeId, x.PhysicalPath)).ToList();
        Db.MultipartUploads.Remove(upload);
        await Db.SaveChangesAsync(cancellationToken);

        foreach (var (partNodeId, partPath) in partsToDelete)
        {
            try { await BlobRouter.DeleteFromNodeAsync(partNodeId, partPath, deleteSidecar: false, CancellationToken.None); }
            catch { /* Cleanup runner will retry any orphan */ }
        }

        await AuditLogs.WriteAsync(
            "ApiMultipartCompleted",
            actor: authentication.AccessKey,
            bucketId: result.BucketId,
            objectId: result.Id,
            objectVersionId: result.CurrentVersionId,
            details: $"Key={key}; Parts={orderedParts.Count}; Bytes={totalBytes}; ETag={compositeETag}",
            cancellationToken: cancellationToken);

        return S3Xml(new XDocument(new XElement(S3Namespace + "CompleteMultipartUploadResult",
            new XElement(S3Namespace + "Location", $"{Request.Scheme}://{Request.Host}/{bucket}/{key}"),
            new XElement(S3Namespace + "Bucket", bucket),
            new XElement(S3Namespace + "Key", key),
            new XElement(S3Namespace + "ETag", $"\"{compositeETag}\""))), StatusCodes.Status200OK);
    }

    private async Task<IActionResult> ListPartsAsync(
        string bucket,
        string key,
        string uploadIdText,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParseExact(uploadIdText, "N", out var uploadId) && !Guid.TryParse(uploadIdText, out uploadId))
            return S3Error("NoSuchUpload", "The specified multipart upload does not exist.", StatusCodes.Status404NotFound, bucket, key);

        var upload = await Db.MultipartUploads
            .AsNoTracking()
            .Include(x => x.Bucket)
            .Include(x => x.Parts)
            .SingleOrDefaultAsync(x => x.Id == uploadId && x.Bucket!.Name == bucket && x.Key == key, cancellationToken);
        if (upload is null)
            return S3Error("NoSuchUpload", "The specified multipart upload does not exist.", StatusCodes.Status404NotFound, bucket, key);

        var parts = upload.Parts.OrderBy(x => x.PartNumber).Select(part => new XElement(S3Namespace + "Part",
            new XElement(S3Namespace + "PartNumber", part.PartNumber.ToString(CultureInfo.InvariantCulture)),
            new XElement(S3Namespace + "LastModified", part.UploadedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)),
            new XElement(S3Namespace + "ETag", $"\"{part.Md5Hash}\""),
            new XElement(S3Namespace + "Size", part.Size.ToString(CultureInfo.InvariantCulture))));

        return S3Xml(new XDocument(new XElement(S3Namespace + "ListPartsResult",
            new XElement(S3Namespace + "Bucket", bucket),
            new XElement(S3Namespace + "Key", key),
            new XElement(S3Namespace + "UploadId", upload.Id.ToString("N")),
            new XElement(S3Namespace + "IsTruncated", "false"),
            parts)), StatusCodes.Status200OK);
    }

    private async Task<IActionResult> ListMultipartUploadsAsync(string bucket, CancellationToken cancellationToken)
    {
        var uploads = await Db.MultipartUploads
            .AsNoTracking()
            .Include(x => x.Bucket)
            .Where(x => x.Bucket!.Name == bucket)
            .OrderBy(x => x.Key)
            .ThenBy(x => x.CreatedUtc)
            .Take(1000)
            .ToListAsync(cancellationToken);

        var entries = uploads.Select(upload => new XElement(S3Namespace + "Upload",
            new XElement(S3Namespace + "Key", upload.Key),
            new XElement(S3Namespace + "UploadId", upload.Id.ToString("N")),
            new XElement(S3Namespace + "Initiated", upload.CreatedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture))));

        return S3Xml(new XDocument(new XElement(S3Namespace + "ListMultipartUploadsResult",
            new XElement(S3Namespace + "Bucket", bucket),
            new XElement(S3Namespace + "IsTruncated", "false"),
            entries)), StatusCodes.Status200OK);
    }

    private async Task<IActionResult> AbortMultipartUploadAsync(
        string bucket,
        string key,
        string uploadIdText,
        string accessKey,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParseExact(uploadIdText, "N", out var uploadId) && !Guid.TryParse(uploadIdText, out uploadId))
            return S3Error("NoSuchUpload", "The specified multipart upload does not exist.", StatusCodes.Status404NotFound, bucket, key);

        var upload = await Db.MultipartUploads
            .Include(x => x.Bucket)
            .Include(x => x.Parts)
            .SingleOrDefaultAsync(x => x.Id == uploadId && x.Bucket!.Name == bucket && x.Key == key, cancellationToken);
        if (upload is null)
            return S3Error("NoSuchUpload", "The specified multipart upload does not exist.", StatusCodes.Status404NotFound, bucket, key);

        var partsToDelete = upload.Parts.Select(x => (x.NodeId, x.PhysicalPath)).ToList();
        Db.MultipartUploads.Remove(upload);
        await Db.SaveChangesAsync(cancellationToken);

        foreach (var (partNodeId, partPath) in partsToDelete)
        {
            try { await BlobRouter.DeleteFromNodeAsync(partNodeId, partPath, deleteSidecar: false, CancellationToken.None); }
            catch { /* Ignore */ }
        }

        await AuditLogs.WriteAsync(
            "ApiMultipartAborted",
            actor: accessKey,
            bucketId: upload.BucketId,
            details: $"Key={key}; UploadId={upload.Id:N}",
            cancellationToken: cancellationToken);

        return NoContent();
    }

    private sealed class ConcatenatedPartStream(
        Core.Interfaces.IClusterBlobRouter router,
        IReadOnlyList<(string NodeId, string PhysicalPath)> parts) : Stream
    {
        private int currentIndex = -1;
        private Stream? currentStream;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            while (true)
            {
                if (currentStream is null)
                {
                    currentIndex++;
                    if (currentIndex >= parts.Count) return 0;
                    var (nodeId, path) = parts[currentIndex];
                    currentStream = await router.OpenNodeReadAsync(nodeId, path, cancellationToken)
                        ?? throw new FileNotFoundException($"Multipart part file '{path}' on node '{nodeId}' is missing.");
                }

                var read = await currentStream.ReadAsync(buffer, cancellationToken);
                if (read > 0) return read;

                await currentStream.DisposeAsync();
                currentStream = null;
            }
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) currentStream?.Dispose();
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            if (currentStream is not null)
                await currentStream.DisposeAsync();
            await base.DisposeAsync();
        }
    }
}
