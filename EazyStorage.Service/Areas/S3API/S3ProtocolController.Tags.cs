using System.Xml;
using System.Xml.Linq;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Infrastructure.Helper;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Areas.S3API;

public sealed partial class S3ProtocolController
{
    private async Task<IActionResult> HandleTagsAsync(string bucket, string key, string accessKey, CancellationToken cancellationToken)
    {
        if (Request.Query.ContainsKey("versionId"))
            return S3Error("NotImplemented", "Version-specific tagging is not supported.", StatusCodes.Status501NotImplemented, bucket, key);

        var keyHash = ObjectHash.ComputeNormalized(key);
        var storedObject = await Db.Objects.Include(x => x.Tags)
            .SingleOrDefaultAsync(x => x.Bucket!.Name == bucket && x.KeyHash == keyHash, cancellationToken);
        if (storedObject is null)
            return S3Error("NoSuchKey", "The specified key does not exist.", StatusCodes.Status404NotFound, bucket, key);

        if (HttpMethods.IsGet(Request.Method))
        {
            return S3Xml(new XDocument(new XElement(S3Namespace + "Tagging",
                new XElement(S3Namespace + "TagSet", storedObject.Tags.OrderBy(x => x.Key, StringComparer.Ordinal).Select(tag =>
                    new XElement(S3Namespace + "Tag", new XElement(S3Namespace + "Key", tag.Key), new XElement(S3Namespace + "Value", tag.Value)))))),
                StatusCodes.Status200OK);
        }

        var tags = new Dictionary<string, string>(StringComparer.Ordinal);
        if (HttpMethods.IsPut(Request.Method))
        {
            try
            {
                var body = Request.Headers["X-Amz-Content-Sha256"].ToString().StartsWith("STREAMING-", StringComparison.Ordinal)
                    ? await AwsChunkedDecoder.DecodeAsync(Request.Body, cancellationToken) : Request.Body;
                using var reader = XmlReader.Create(body, new XmlReaderSettings
                {
                    Async = true, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 32_768
                });
                var document = await XDocument.LoadAsync(reader, LoadOptions.None, cancellationToken);
                var root = document.Root;
                var tagSet = root?.Element(S3Namespace + "TagSet");
                if (root?.Name != S3Namespace + "Tagging" || tagSet is null || root.Elements().Count() != 1)
                    throw new XmlException();
                foreach (var tag in tagSet.Elements())
                {
                    var name = tag.Element(S3Namespace + "Key")?.Value;
                    var value = tag.Element(S3Namespace + "Value")?.Value;
                    if (tag.Name != S3Namespace + "Tag" || tag.Elements().Count() != 2
                        || string.IsNullOrEmpty(name) || name.Length > 128 || value is null || value.Length > 256
                        || name.StartsWith("aws:", StringComparison.OrdinalIgnoreCase) || !tags.TryAdd(name, value) || tags.Count > 10)
                        return S3Error("InvalidTag", "Provide at most ten unique tags with keys of 1–128 characters and values of at most 256 characters; aws: keys are reserved.", StatusCodes.Status400BadRequest, bucket, key);
                }
            }
            catch (XmlException)
            {
                return S3Error("MalformedXML", "The tagging XML is invalid.", StatusCodes.Status400BadRequest, bucket, key);
            }
        }

        foreach (var existing in storedObject.Tags.ToList())
        {
            if (tags.TryGetValue(existing.Key, out var value) && value == existing.Value)
                tags.Remove(existing.Key);
            else
                Db.ObjectTags.Remove(existing);
        }
        foreach (var tag in tags)
            Db.ObjectTags.Add(new ObjectTag { Id = Guid.NewGuid(), StoredObjectId = storedObject.Id, Key = tag.Key, Value = tag.Value });
        await Db.SaveChangesAsync(cancellationToken);
        await AuditLogs.WriteAsync("ApiObjectTagsUpdate", actor: accessKey, bucketId: storedObject.BucketId,
            objectId: storedObject.Id, details: $"Key={key}", cancellationToken: cancellationToken);
        return HttpMethods.IsDelete(Request.Method) ? NoContent() : Ok();
    }
}
