using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Infrastructure.Helper;
using EazyStorage.Service.Core.Models;
using Microsoft.AspNetCore.Mvc;

namespace EazyStorage.Service.Areas.S3API;

public sealed partial class S3ProtocolController
{
    [HttpPost("{bucket}")]
    public async Task<IActionResult> DeleteObjects(string bucket, CancellationToken cancellationToken)
    {
        if (!Request.Query.ContainsKey("delete")) return S3Error("NotImplemented", "This bucket operation is not supported.", 501, bucket);
        var authentication = await AuthenticateAsync(bucket, ApiKeyPermission.ReadWrite, cancellationToken);
        if (authentication.Error is not null) return authentication.Error;
        if (authentication.AccessKey is not { } accessKey) return Unauthorized();
        const int limit = 2 * 1024 * 1024;
        using var buffer = new MemoryStream();
        var bytes = new byte[8192];
        int read;
        while ((read = await Request.Body.ReadAsync(bytes, cancellationToken)) != 0)
        {
            if (buffer.Length + read > limit) return S3Error("MalformedXML", "Delete request is too large.", 400, bucket);
            buffer.Write(bytes, 0, read);
        }
        var checksum = Request.Headers.ContentMD5.ToString();
        if (string.IsNullOrEmpty(checksum)) return S3Error("MissingContentMD5", "Content-MD5 is required.", 400, bucket);
        if (checksum != Convert.ToBase64String(MD5.HashData(buffer.ToArray())))
            return S3Error("BadDigest", "Content-MD5 does not match the request body.", 400, bucket);
        buffer.Position = 0;
        XDocument document;
        try
        {
            using var reader = XmlReader.Create(buffer, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = limit });
            document = XDocument.Load(reader);
        }
        catch (XmlException) { return S3Error("MalformedXML", "The delete XML is invalid.", 400, bucket); }
        var root = document.Root;
        if (root is null || root.Name.LocalName != "Delete" || root.Name.Namespace != S3Namespace && root.Name.Namespace != XNamespace.None)
            return S3Error("MalformedXML", "A Delete document is required.", 400, bucket);
        var ns = root.Name.Namespace;
        var entries = root.Elements(ns + "Object").ToList();
        var quietText = root.Element(ns + "Quiet")?.Value ?? "false";
        if (entries.Count is < 1 or > 1000 || root.Elements().Any(x => x.Name != ns + "Object" && x.Name != ns + "Quiet")
            || root.Elements(ns + "Quiet").Count() > 1 || quietText is not ("true" or "false")
            || entries.Any(x => x.Elements(ns + "Key").Count() != 1 || !ObjectKeyValidator.IsValid(x.Element(ns + "Key")!.Value)
                || x.Elements().Any(e => e.Name != ns + "Key" && e.Name != ns + "VersionId")))
            return S3Error("MalformedXML", "Specify 1 to 1000 valid object keys and an optional Quiet boolean.", 400, bucket);
        var result = new XElement(S3Namespace + "DeleteResult");
        foreach (var entry in entries)
        {
            var key = entry.Element(ns + "Key")!.Value;
            if (entry.Element(ns + "VersionId") is not null)
            {
                result.Add(DeleteError(key, "NotImplemented", "Version-specific deletion is not supported."));
                continue;
            }
            try
            {
                await StorageService.DeleteAsync(bucket, key, cancellationToken, accessKey);
                if (quietText != "true") result.Add(new XElement(S3Namespace + "Deleted", new XElement(S3Namespace + "Key", key)));
            }
            catch (StorageObjectProtectedException exception) { result.Add(DeleteError(key, "AccessDenied", exception.Message)); }
        }
        return S3Xml(new XDocument(result), 200);
    }

    private static XElement DeleteError(string key, string code, string message) => new(S3Namespace + "Error",
        new XElement(S3Namespace + "Key", key), new XElement(S3Namespace + "Code", code), new XElement(S3Namespace + "Message", message));
}
