using System.Xml.Linq;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace EazyStorage.Tests;

public sealed partial class RecycleBinTests
{
    private const string InvoiceTags = "<Tagging xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"><TagSet><Tag><Key>invoice</Key><Value></Value></Tag><Tag><Key>department</Key><Value>accounts</Value></Tag></TagSet></Tagging>";

    [Fact]
    public async Task S3TagsRoundTripReplaceAndDeleteWithoutChangingFileVersions()
    {
        await SeedS3KeyAsync();
        var uploaded = await UploadAsync("invoice.txt", "content");
        var originalVersion = uploaded.CurrentVersionId;
        using var services = S3Services();
        var put = SignedController(services, "PUT", "/test-bucket/invoice.txt", InvoiceTags, "?tagging");
        Assert.IsType<OkResult>(await put.PutObject("test-bucket", "invoice.txt", Token));
        db.ChangeTracker.Clear();
        var read = SignedController(services, "GET", "/test-bucket/invoice.txt", query: "?tagging");
        var result = Assert.IsType<ContentResult>(await read.GetObject("test-bucket", "invoice.txt", Token));
        XNamespace ns = "http://s3.amazonaws.com/doc/2006-03-01/";
        var tags = XDocument.Parse(result.Content!).Descendants(ns + "Tag").ToList();
        Assert.Equal(2, tags.Count);
        Assert.Contains(tags, tag => tag.Element(ns + "Key")!.Value == "invoice" && tag.Element(ns + "Value")!.Value == "");
        var replace = SignedController(services, "PUT", "/test-bucket/invoice.txt", InvoiceTags.Replace("accounts", "finance"), "?tagging");
        Assert.IsType<OkResult>(await replace.PutObject("test-bucket", "invoice.txt", Token));
        db.ChangeTracker.Clear();
        Assert.Equal("finance", await db.ObjectTags.Where(x => x.Key == "department").Select(x => x.Value).SingleAsync());
        var delete = SignedController(services, "DELETE", "/test-bucket/invoice.txt", query: "?tagging");
        Assert.IsType<NoContentResult>(await delete.DeleteObject("test-bucket", "invoice.txt", Token));
        db.ChangeTracker.Clear();
        Assert.Empty(await db.ObjectTags.ToListAsync());
        Assert.Equal(originalVersion, (await storage.GetAsync("test-bucket", "invoice.txt", Token))!.CurrentVersionId);
        Assert.Single(await db.ObjectVersions.ToListAsync());
        Assert.Single(objects.Files);
    }

    [Theory]
    [InlineData("<bad/>", "MalformedXML")]
    [InlineData("<Tagging xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"><TagSet><Tag><Key>a</Key><Value>1</Value></Tag><Tag><Key>a</Key><Value>2</Value></Tag></TagSet></Tagging>", "InvalidTag")]
    [InlineData("<Tagging xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"><TagSet><Tag><Key>aws:reserved</Key><Value>1</Value></Tag></TagSet></Tagging>", "InvalidTag")]
    public async Task S3RejectsInvalidTagsWithoutReplacingFileContent(string body, string code)
    {
        await SeedS3KeyAsync();
        await UploadAsync("invoice.txt", "content");
        using var services = S3Services();
        var put = SignedController(services, "PUT", "/test-bucket/invoice.txt", body, "?tagging");
        var error = Assert.IsType<ContentResult>(await put.PutObject("test-bucket", "invoice.txt", Token));
        Assert.Equal(400, error.StatusCode);
        Assert.Contains(code, error.Content);
        Assert.Empty(await db.ObjectTags.ToListAsync());
        Assert.Single(await db.ObjectVersions.ToListAsync());
    }

    [Fact]
    public async Task S3TagsRespectMissingRecycledAndVersionSpecificObjects()
    {
        await SeedS3KeyAsync();
        await UploadAsync("invoice.txt", "content");
        using var services = S3Services();
        var version = SignedController(services, "GET", "/test-bucket/invoice.txt", query: "?tagging&versionId=unsupported");
        Assert.Equal(501, Assert.IsType<ContentResult>(await version.GetObject("test-bucket", "invoice.txt", Token)).StatusCode);
        await storage.DeleteAsync("test-bucket", "invoice.txt", Token);
        db.ChangeTracker.Clear();
        var recycled = SignedController(services, "GET", "/test-bucket/invoice.txt", query: "?tagging");
        Assert.Equal(404, Assert.IsType<ContentResult>(await recycled.GetObject("test-bucket", "invoice.txt", Token)).StatusCode);
        var missing = SignedController(services, "PUT", "/test-bucket/missing", InvoiceTags, "?tagging");
        Assert.Equal(404, Assert.IsType<ContentResult>(await missing.PutObject("test-bucket", "missing", Token)).StatusCode);
    }

    [Fact]
    public async Task S3FolderPaginationAdvancesAcrossMixedAndFolderOnlyPages()
    {
        await SeedS3KeyAsync();
        await UploadAsync("a/one", "1");
        await UploadAsync("a/two", "2");
        await UploadAsync("b.txt", "3");
        await UploadAsync("c/one", "4");
        using var services = S3Services();
        XNamespace ns = "http://s3.amazonaws.com/doc/2006-03-01/";
        string? token = null;
        var entries = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            var list = SignedController(services, "GET", "/test-bucket", query: "?list-type=2&delimiter=%2F&max-keys=1" + (token is null ? "" : "&continuation-token=" + Uri.EscapeDataString(token)));
            var xml = XDocument.Parse(Assert.IsType<ContentResult>(await list.ListObjects("test-bucket", Token)).Content!);
            var entry = xml.Root!.Elements().Single(x => x.Name == ns + "Contents" || x.Name == ns + "CommonPrefixes");
            entries.Add((entry.Element(ns + "Key") ?? entry.Element(ns + "Prefix"))!.Value);
            token = xml.Root.Element(ns + "NextContinuationToken")?.Value;
        }
        Assert.Equal(new[] { "a/", "b.txt", "c/" }, entries);
        Assert.Null(token);
        var zero = SignedController(services, "GET", "/test-bucket", query: "?list-type=2&max-keys=0");
        Assert.Equal(200, Assert.IsType<ContentResult>(await zero.ListObjects("test-bucket", Token)).StatusCode);
    }
}
