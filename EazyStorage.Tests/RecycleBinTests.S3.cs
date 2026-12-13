using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Areas.AdminAPI.Controllers;
using EazyStorage.Service.Areas.AdminAPI.Models;
using EazyStorage.Service.Areas.S3API;
using EazyStorage.Service.Authentication;
using EazyStorage.Service.Core.Interfaces;
using EazyStorage.Service.Core.Models;
using EazyStorage.Service.Operations;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace EazyStorage.Tests;

public sealed partial class RecycleBinTests
{
    private const string S3ApiKey = "test-api-key";

    private readonly IDataProtectionProvider s3DataProtection = new EphemeralDataProtectionProvider();

    private async Task SeedS3KeyAsync(bool edit = true)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["APIKey"] = S3ApiKey })
            .Build();
        var audit = new AuditLogWriter(db, new HttpContextAccessor(), NullLogger<AuditLogWriter>.Instance);
        var service = new ApiKeyService(db, s3DataProtection, config, audit, NullLogger<ApiKeyService>.Instance);
        var key = await service.SyncSystemDefaultKeyAsync(Token);
        if (!edit)
        {
            key.GlobalPermission = ApiKeyPermission.ReadOnly;
            await db.SaveChangesAsync(Token);
        }
    }

    private ServiceProvider S3Services()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["APIKey"] = S3ApiKey })
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton(db);
        services.AddSingleton<IConfiguration>(config);
        services.AddSingleton(s3DataProtection);
        services.AddSingleton<IStorageService>(storage);
        services.AddSingleton<IAuditLogWriter>(new AuditLogWriter(db, new HttpContextAccessor(), NullLogger<AuditLogWriter>.Instance));
        services.AddSingleton<ILogger<ApiKeyService>>(NullLogger<ApiKeyService>.Instance);
        services.AddScoped<IApiKeyService, ApiKeyService>();
        return services.BuildServiceProvider();
    }

    private S3ProtocolController SignedController(IServiceProvider services, string method, string path, string body = "", string query = "", Dictionary<string, string>? headers = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["APIKey"] = S3ApiKey }).Build();
        var controller = new S3ProtocolController(objects, configuration) { ControllerContext = CreateControllerContext(services) };
        var request = controller.Request;
        request.Method = method; request.Path = path; request.Host = new HostString("localhost");
        request.QueryString = new QueryString(query); request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        if (headers is not null) foreach (var pair in headers) request.Headers[pair.Key] = pair.Value;
        var date = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var day = date[..8];
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body))).ToLowerInvariant();
        request.Headers["x-amz-date"] = date; request.Headers["x-amz-content-sha256"] = hash;
        var names = request.Headers.Keys.Where(x => !x.Equals("Host", StringComparison.OrdinalIgnoreCase)).Select(x => x.ToLowerInvariant()).Append("host").OrderBy(x => x, StringComparer.Ordinal).ToArray();
        var canonicalHeaders = string.Concat(names.Select(x => x + ":" + (x == "host" ? "localhost" : string.Join(' ', request.Headers[x].ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))) + "\n"));
        var canonicalQuery = string.Join('&', request.Query.SelectMany(x => x.Value.Select(v => (Key: Uri.EscapeDataString(x.Key), Value: Uri.EscapeDataString(v ?? "")))).OrderBy(x => x.Key, StringComparer.Ordinal).ThenBy(x => x.Value, StringComparer.Ordinal).Select(x => x.Key + "=" + x.Value));
        var signedNames = string.Join(';', names);
        var canonical = string.Join('\n', method, string.Join('/', path.Split('/').Select(Uri.EscapeDataString)), canonicalQuery, canonicalHeaders, signedNames, hash);
        var scope = day + "/us-east-1/s3/aws4_request";
        var toSign = string.Join('\n', "AWS4-HMAC-SHA256", date, scope, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant());
        byte[] H(byte[] key, string text) => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(text));
        var signingKey = H(H(H(H(Encoding.UTF8.GetBytes("AWS4" + S3ApiKey), day), "us-east-1"), "s3"), "aws4_request");
        request.Headers.Authorization = $"AWS4-HMAC-SHA256 Credential={S3ApiKey}/{scope}, SignedHeaders={signedNames}, Signature={Convert.ToHexString(H(signingKey, toSign)).ToLowerInvariant()}";
        return controller;
    }

    [Fact]
    public async Task S3CopyPreservesMetadataAndReplaceSupportsSelfCopy()
    {
        await SeedS3KeyAsync();
        using var services = S3Services();
        var upload = SignedController(services, "PUT", "/test-bucket/source.txt", "content", headers: new()
        { ["Content-Type"] = "text/plain", ["x-amz-meta-owner"] = "team", ["Cache-Control"] = "max-age=60", ["Content-Disposition"] = "attachment; filename=source.txt" });
        Assert.IsType<OkResult>(await upload.PutObject("test-bucket", "source.txt", Token));
        db.ChangeTracker.Clear();
        var copy = SignedController(services, "PUT", "/test-bucket/copy.txt", headers: new() { ["x-amz-copy-source"] = "/test-bucket/source.txt" });
        Assert.Equal(200, Assert.IsType<ContentResult>(await copy.PutObject("test-bucket", "copy.txt", Token)).StatusCode);
        db.ChangeTracker.Clear();
        var head = SignedController(services, "HEAD", "/test-bucket/copy.txt");
        Assert.IsType<OkResult>(await head.HeadObject("test-bucket", "copy.txt", Token));
        Assert.Equal("team", head.Response.Headers["x-amz-meta-owner"]);
        Assert.Equal("max-age=60", head.Response.Headers.CacheControl);
        Assert.Equal("attachment; filename=source.txt", head.Response.Headers.ContentDisposition);
        Assert.Single(objects.Files);
        var replace = SignedController(services, "PUT", "/test-bucket/copy.txt", headers: new()
        { ["x-amz-copy-source"] = "/test-bucket/copy.txt", ["x-amz-metadata-directive"] = "REPLACE", ["x-amz-meta-owner"] = "new", ["Content-Type"] = "application/json" });
        Assert.Equal(200, Assert.IsType<ContentResult>(await replace.PutObject("test-bucket", "copy.txt", Token)).StatusCode);
        db.ChangeTracker.Clear();
        var result = await storage.GetAsync("test-bucket", "copy.txt", Token);
        Assert.Equal("application/json", result!.CurrentVersion!.ContentType);
        Assert.Null(result.CurrentVersion.CacheControl);
        Assert.Equal("new", ObjectHttpMetadata.From(result.CurrentVersion.UserMetadataJson, null, null).UserMetadata["owner"]);
        Assert.Equal(3, Assert.Single(objects.Metadata).Value.ObjectVersions.Count);
    }

    [Fact]
    public async Task S3CopyHonorsQuotaAndAllowsCrossBucketAccess()
    {
        await SeedS3KeyAsync();
        var otherBucket = new Bucket { Id = Guid.NewGuid(), Name = "other-bucket" };
        db.Buckets.Add(otherBucket);
        await db.SaveChangesAsync();
        await storage.PutAsync("other-bucket", "secret.txt", "text/plain", new MemoryStream(Encoding.UTF8.GetBytes("hi")), Token);
        await UploadAsync("source.txt", "12345");
        await SetQuotaAsync(5);
        using var services = S3Services();
        var crossBucketHead = SignedController(services, "HEAD", "/other-bucket");
        Assert.IsType<NoContentResult>(await crossBucketHead.HeadBucket("other-bucket", Token));
        var autoCreatedHead = SignedController(services, "HEAD", "/auto-created-bucket");
        Assert.IsType<NoContentResult>(await autoCreatedHead.HeadBucket("auto-created-bucket", Token));
        Assert.True(await db.Buckets.AnyAsync(x => x.Name == "auto-created-bucket", Token));
        var crossBucketCopy = SignedController(services, "PUT", "/other-bucket/copied.txt", headers: new() { ["x-amz-copy-source"] = "/test-bucket/source.txt" });
        Assert.Equal(200, Assert.IsType<ContentResult>(await crossBucketCopy.PutObject("other-bucket", "copied.txt", Token)).StatusCode);
        var copy = SignedController(services, "PUT", "/test-bucket/copy.txt", headers: new() { ["x-amz-copy-source"] = "/test-bucket/source.txt" });
        Assert.Contains("QuotaExceeded", Assert.IsType<ContentResult>(await copy.PutObject("test-bucket", "copy.txt", Token)).Content);
        Assert.Equal(3, await db.Objects.CountAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task S3BulkDeleteReturnsPerKeyProtectionErrors(bool quiet)
    {
        await SeedS3KeyAsync();
        await UploadAsync("normal.txt", "normal");
        var protectedFile = await UploadAsync("protected.txt", "important");
        await AdminStorage().SetProtectionAsync(bucketId, protectedFile.Id, true, "Keep", Token);
        using var services = S3Services();
        var xml = $"<Delete xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"><Object><Key>normal.txt</Key></Object><Object><Key>protected.txt</Key></Object><Object><Key>missing.txt</Key></Object><Quiet>{quiet.ToString().ToLowerInvariant()}</Quiet></Delete>";
        var controller = SignedController(services, "POST", "/test-bucket", xml, "?delete", new() { ["Content-MD5"] = Convert.ToBase64String(MD5.HashData(Encoding.UTF8.GetBytes(xml))) });
        var response = Assert.IsType<ContentResult>(await controller.DeleteObjects("test-bucket", Token));
        Assert.Equal(200, response.StatusCode);
        Assert.Contains("AccessDenied", response.Content);
        Assert.Equal(!quiet, response.Content!.Contains("<Deleted>"));
        db.ChangeTracker.Clear();
        Assert.Single(await db.Objects.ToListAsync());
        Assert.NotNull((await db.Objects.IgnoreQueryFilters().SingleAsync(x => x.Key == "normal.txt")).DeletedUtc);
    }

    [Fact]
    public async Task S3BulkDeleteRejectsInvalidChecksumWithoutMutations()
    {
        await SeedS3KeyAsync(); await UploadAsync("normal.txt", "normal");
        using var services = S3Services();
        var controller = SignedController(services, "POST", "/test-bucket", "<Delete><Object><Key>normal.txt</Key></Object></Delete>", "?delete", new() { ["Content-MD5"] = "invalid" });
        Assert.Contains("BadDigest", Assert.IsType<ContentResult>(await controller.DeleteObjects("test-bucket", Token)).Content);
        Assert.Single(await db.Objects.ToListAsync());
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("0", 0L)]
    [InlineData("1.5", 1500000000L)]
    public void GBQuotaConvertsWithoutChangingUnlimitedDefaults(string? value, long? expected)
    {
        Assert.Equal(expected, BucketQuota.Resolve(value is null ? null : decimal.Parse(value, CultureInfo.InvariantCulture)));
        Assert.Throws<ArgumentException>(() => BucketQuota.Resolve(-1));
        Assert.Throws<ArgumentException>(() => BucketQuota.Resolve(decimal.MaxValue));
        Assert.Throws<ArgumentException>(() => BucketQuota.Resolve(1, 1));
    }

    [Fact]
    public async Task ManagementQuotaCanBeSetInGBAndClearedToUnlimited()
    {
        using var services = S3Services();
        var controller = new BucketsController(mutationLock) { ControllerContext = CreateControllerContext(services) };
        Assert.IsType<OkObjectResult>(await controller.UpdateQuota(bucketId, new UpdateBucketQuotaRequest { QuotaGB = 1.5m }, Token));
        Assert.Equal(1500000000L, await db.Buckets.Select(x => x.QuotaBytes).SingleAsync());
        Assert.IsType<OkObjectResult>(await controller.UpdateQuota(bucketId, new UpdateBucketQuotaRequest(), Token));
        Assert.Null(await db.Buckets.Select(x => x.QuotaBytes).SingleAsync());
        Assert.IsType<BadRequestObjectResult>(await controller.UpdateQuota(bucketId, new UpdateBucketQuotaRequest { QuotaGB = -1 }, Token));
    }

    [Theory]
    [InlineData("<Delete><Object><Key>normal.txt</Key></Object><Object><Key></Key></Object></Delete>")]
    [InlineData("<!DOCTYPE Delete [<!ENTITY x 'normal.txt'>]><Delete><Object><Key>&x;</Key></Object></Delete>")]
    public async Task MalformedBulkRequestsDoNotPartiallyDeleteFiles(string xml)
    {
        await SeedS3KeyAsync(); await UploadAsync("normal.txt", "normal");
        using var services = S3Services();
        var controller = SignedController(services, "POST", "/test-bucket", xml, "?delete", new()
        { ["Content-MD5"] = Convert.ToBase64String(MD5.HashData(Encoding.UTF8.GetBytes(xml))) });
        Assert.Contains("MalformedXML", Assert.IsType<ContentResult>(await controller.DeleteObjects("test-bucket", Token)).Content);
        Assert.Single(await db.Objects.ToListAsync());
    }
}
