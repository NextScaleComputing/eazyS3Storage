using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using EazyStorage.Infrastructure.Data;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Areas.S3API;
using EazyStorage.Service.Authentication;
using EazyStorage.Service.Configuration;
using EazyStorage.Service.Core.Interfaces;
using EazyStorage.Service.Core.Models;
using EazyStorage.Service.Core.Services;
using EazyStorage.Service.Operations;
using EazyStorage.Service.Storage;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace EazyStorage.Tests;

public sealed class SingleNodeEnterpriseFeaturesTests : IAsyncLifetime
{
    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly MemoryObjectStorage objectStorage = new();
    private readonly StorageMutationLock mutationLock = new();
    private readonly IDataProtectionProvider dataProtection = new EphemeralDataProtectionProvider();
    private StorageDbContext db = null!;
    private StorageService storage = null!;
    private AuditLogWriter audit = null!;
    private IConfiguration config = null!;
    private ApiKeyService apiKeyService = null!;
    private const string AccessKey = "ENTERPRISE_ACCESS";
    private const string SecretKey = "ENTERPRISE_SECRET_KEY_12345";

    public async Task InitializeAsync()
    {
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<StorageDbContext>()
            .UseSqlite(connection)
            .Options;
        db = new StorageDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var adminContext = new StorageOperationContext { Actor = "admin", IsAdministrator = true };
        storage = new StorageService(db, objectStorage, mutationLock, adminContext);
        audit = new AuditLogWriter(db, new HttpContextAccessor(), NullLogger<AuditLogWriter>.Instance);
        config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["S3:DefaultAccessKey"] = AccessKey,
                ["S3:DefaultSecretKey"] = SecretKey
            })
            .Build();
        apiKeyService = new ApiKeyService(db, dataProtection, config, audit, NullLogger<ApiKeyService>.Instance);
        await apiKeyService.SyncSystemDefaultKeyAsync(CancellationToken.None);
    }

    public async Task DisposeAsync()
    {
        await db.DisposeAsync();
        await connection.DisposeAsync();
        mutationLock.Dispose();
    }

    [Fact]
    public async Task ChunkedAesGcmEncryptionSupportsRandomAccessSeekingKeyRotationPlaintextFallbackAndTamperDetection()
    {
        var keyV1 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var keyV2 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var svcV1 = new BlobEncryptionService(Options.Create(new BlobEncryptionOptions { MasterKey = keyV1, ChunkSizeBytes = 16_384 }));
        Assert.True(svcV1.IsEnabled);

        // Multi-chunk payload (50 KB across 4 chunks of 16 KB)
        var plaintext = RandomNumberGenerator.GetBytes(50_000);
        var encryptedBuffer = new MemoryStream();
        var stored = await svcV1.WriteEncryptedAsync(
            new MemoryStream(plaintext),
            encryptedBuffer,
            (s, d, ct) => s.WriteAsync(d, ct).AsTask(),
            CancellationToken.None);

        Assert.True(stored.IsEncrypted);
        Assert.Equal(plaintext.Length, stored.Length);
        var diskBytes = encryptedBuffer.ToArray();
        Assert.Equal("EZSE"u8.ToArray(), diskBytes[..4]);

        // Full read matches plaintext
        await using (var readStream = svcV1.WrapForRead(new MemoryStream(diskBytes)))
        {
            Assert.True(readStream.CanSeek);
            Assert.Equal(plaintext.Length, readStream.Length);

            // Random-access Range read spanning across chunk boundary (bytes 16000..33000)
            readStream.Seek(16_000, SeekOrigin.Begin);
            var slice = new byte[17_000];
            await readStream.ReadExactlyAsync(slice);
            Assert.Equal(plaintext.AsSpan(16_000, 17_000).ToArray(), slice);
        }

        // Master key rotation: svcV2 with PreviousMasterKeys=[keyV1] decrypts v1 blobs transparently
        var svcV2 = new BlobEncryptionService(Options.Create(new BlobEncryptionOptions
        {
            MasterKey = keyV2,
            PreviousMasterKeys = [keyV1],
            ChunkSizeBytes = 16_384
        }));
        await using (var rotatedRead = svcV2.WrapForRead(new MemoryStream(diskBytes)))
        {
            using var output = new MemoryStream();
            await rotatedRead.CopyToAsync(output);
            Assert.Equal(plaintext, output.ToArray());
        }

        // Plaintext legacy blob passes through untouched
        var legacyPlain = "legacy plaintext object"u8.ToArray();
        await using (var legacyRead = svcV2.WrapForRead(new MemoryStream(legacyPlain)))
        {
            using var output = new MemoryStream();
            await legacyRead.CopyToAsync(output);
            Assert.Equal(legacyPlain, output.ToArray());
        }

        // Tampering with ciphertext chunk is caught by AES-GCM tag
        var tampered = (byte[])diskBytes.Clone();
        tampered[200] ^= 0xFF;
        await using var tamperedStream = svcV1.WrapForRead(new MemoryStream(tampered));
        await Assert.ThrowsAnyAsync<CryptographicException>(async () =>
        {
            var buf = new byte[1024];
            await tamperedStream.ReadAsync(buf);
        });
    }

    [Fact]
    public async Task SigV4EnforcesClockSkewWindowAndSupportsPresignedUrlsWithExpiry()
    {
        var bucket = new Bucket { Id = Guid.NewGuid(), Name = "presign-bucket" };
        db.Buckets.Add(bucket);
        await db.SaveChangesAsync();
        await storage.PutAsync("presign-bucket", "doc.txt", "text/plain", new MemoryStream("presigned-hello"u8.ToArray()), CancellationToken.None);

        using var services = BuildS3Services();

        // Skewed timestamp (> 15 min old) rejected with 403 RequestTimeTooSkewed
        var skewedController = SignedHeaderController(services, AccessKey, SecretKey, "GET", "/presign-bucket/doc.txt",
            timestampOverride: DateTimeOffset.UtcNow.AddMinutes(-20));
        var skewedRes = Assert.IsType<ContentResult>(await skewedController.GetObject("presign-bucket", "doc.txt", CancellationToken.None));
        Assert.Equal(403, skewedRes.StatusCode);
        Assert.Contains("RequestTimeTooSkewed", skewedRes.Content);

        // Valid presigned GET URL succeeds
        var presignedGet = PresignedController(services, AccessKey, SecretKey, "GET", "/presign-bucket/doc.txt",
            signedAt: DateTimeOffset.UtcNow.AddSeconds(-10), expiresSeconds: 300);
        var getRes = Assert.IsType<FileStreamResult>(await presignedGet.GetObject("presign-bucket", "doc.txt", CancellationToken.None));
        using (var reader = new StreamReader(getRes.FileStream))
            Assert.Equal("presigned-hello", await reader.ReadToEndAsync());

        // Expired presigned URL rejected with 403 AccessDenied
        var expiredPresigned = PresignedController(services, AccessKey, SecretKey, "GET", "/presign-bucket/doc.txt",
            signedAt: DateTimeOffset.UtcNow.AddMinutes(-10), expiresSeconds: 60);
        var expiredRes = Assert.IsType<ContentResult>(await expiredPresigned.GetObject("presign-bucket", "doc.txt", CancellationToken.None));
        Assert.Equal(403, expiredRes.StatusCode);
        Assert.Contains("expired", expiredRes.Content!, StringComparison.OrdinalIgnoreCase);

        // Streaming SHA-256 mismatch on single-PUT rejected with 400 XAmzContentSHA256Mismatch
        var badHashPut = SignedHeaderController(services, AccessKey, SecretKey, "PUT", "/presign-bucket/bad.txt",
            body: "actual-body", overrideContentSha256: new string('a', 64));
        var badHashRes = Assert.IsType<ContentResult>(await badHashPut.PutObject("presign-bucket", "bad.txt", CancellationToken.None));
        Assert.Equal(400, badHashRes.StatusCode);
        Assert.Contains("XAmzContentSHA256Mismatch", badHashRes.Content);
    }

    [Fact]
    public async Task S3MultipartUploadCompletesWithCompositeETagAndSupportsAbort()
    {
        var bucket = new Bucket { Id = Guid.NewGuid(), Name = "mp-bucket" };
        db.Buckets.Add(bucket);
        await db.SaveChangesAsync();

        using var services = BuildS3Services();

        // 1. Initiate multipart upload
        var initCtrl = SignedHeaderController(services, AccessKey, SecretKey, "POST", "/mp-bucket/large.bin", query: "?uploads");
        var initRes = Assert.IsType<ContentResult>(await initCtrl.PostObject("mp-bucket", "large.bin", CancellationToken.None));
        Assert.Equal(200, initRes.StatusCode);
        var uploadId = XDocument.Parse(initRes.Content!).Descendants().First(x => x.Name.LocalName == "UploadId").Value;

        // 2. Upload part 1 and part 2
        var part1Data = "FIRST_PART_DATA_" + new string('A', 100);
        var part2Data = "SECOND_PART_DATA_" + new string('B', 100);
        var p1Ctrl = SignedHeaderController(services, AccessKey, SecretKey, "PUT", "/mp-bucket/large.bin", body: part1Data, query: $"?partNumber=1&uploadId={uploadId}");
        Assert.IsType<OkResult>(await p1Ctrl.PutObject("mp-bucket", "large.bin", CancellationToken.None));
        var etag1 = p1Ctrl.Response.Headers.ETag.ToString();

        var p2Ctrl = SignedHeaderController(services, AccessKey, SecretKey, "PUT", "/mp-bucket/large.bin", body: part2Data, query: $"?partNumber=2&uploadId={uploadId}");
        Assert.IsType<OkResult>(await p2Ctrl.PutObject("mp-bucket", "large.bin", CancellationToken.None));
        var etag2 = p2Ctrl.Response.Headers.ETag.ToString();

        // 3. List parts
        var listPartsCtrl = SignedHeaderController(services, AccessKey, SecretKey, "GET", "/mp-bucket/large.bin", query: $"?uploadId={uploadId}");
        var listPartsRes = Assert.IsType<ContentResult>(await listPartsCtrl.GetObject("mp-bucket", "large.bin", CancellationToken.None));
        Assert.Equal(2, XDocument.Parse(listPartsRes.Content!).Descendants().Count(x => x.Name.LocalName == "Part"));

        // 4. Complete multipart upload
        var completeXml = $"<CompleteMultipartUpload><Part><PartNumber>1</PartNumber><ETag>{etag1}</ETag></Part><Part><PartNumber>2</PartNumber><ETag>{etag2}</ETag></Part></CompleteMultipartUpload>";
        var completeCtrl = SignedHeaderController(services, AccessKey, SecretKey, "POST", "/mp-bucket/large.bin", body: completeXml, query: $"?uploadId={uploadId}");
        var completeRes = Assert.IsType<ContentResult>(await completeCtrl.PostObject("mp-bucket", "large.bin", CancellationToken.None));
        Assert.Equal(200, completeRes.StatusCode);
        var finalEtag = XDocument.Parse(completeRes.Content!).Descendants().First(x => x.Name.LocalName == "ETag").Value;
        Assert.EndsWith("-2\"", finalEtag);

        // 5. Verify assembled content via GET
        var getCtrl = SignedHeaderController(services, AccessKey, SecretKey, "GET", "/mp-bucket/large.bin");
        var fileRes = Assert.IsType<FileStreamResult>(await getCtrl.GetObject("mp-bucket", "large.bin", CancellationToken.None));
        using (var reader = new StreamReader(fileRes.FileStream))
            Assert.Equal(part1Data + part2Data, await reader.ReadToEndAsync());
        Assert.Empty(await db.MultipartUploads.ToListAsync());

        // 6. Initiate + Abort
        var abortInit = SignedHeaderController(services, AccessKey, SecretKey, "POST", "/mp-bucket/aborted.bin", query: "?uploads");
        var abortId = XDocument.Parse(Assert.IsType<ContentResult>(await abortInit.PostObject("mp-bucket", "aborted.bin", CancellationToken.None)).Content!)
            .Descendants().First(x => x.Name.LocalName == "UploadId").Value;
        var abortCtrl = SignedHeaderController(services, AccessKey, SecretKey, "DELETE", "/mp-bucket/aborted.bin", query: $"?uploadId={abortId}");
        Assert.IsType<NoContentResult>(await abortCtrl.DeleteObject("mp-bucket", "aborted.bin", CancellationToken.None));
        Assert.Empty(await db.MultipartUploads.ToListAsync());
    }

    [Fact]
    public async Task UnsignedRootRequestRedirectsBrowsersAndReturnsS3AccessDeniedForApiClients()
    {
        using var services = BuildS3Services();

        var browserCtrl = new S3ProtocolController(objectStorage, config)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { RequestServices = services }
            }
        };
        browserCtrl.Request.Method = "GET";
        browserCtrl.Request.Path = "/";
        browserCtrl.Request.Headers.Accept = "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8";

        var browserResult = Assert.IsType<LocalRedirectResult>(await browserCtrl.ListBucketsOrPortal(CancellationToken.None));
        Assert.Equal("/login?ReturnUrl=%2F", browserResult.Url);

        var apiCtrl = new S3ProtocolController(objectStorage, config)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { RequestServices = services }
            }
        };
        apiCtrl.Request.Method = "GET";
        apiCtrl.Request.Path = "/";
        apiCtrl.Request.Headers.Accept = "*/*";

        var apiResult = Assert.IsType<ContentResult>(await apiCtrl.ListBucketsOrPortal(CancellationToken.None));
        Assert.Equal(StatusCodes.Status403Forbidden, apiResult.StatusCode);
        Assert.Contains("<Code>AccessDenied</Code>", apiResult.Content);
    }

    [Fact]
    public async Task S3ListBucketsDeleteBucketVersionsSqlPaginationAndCorsWork()
    {
        var bucketA = new Bucket
        {
            Id = Guid.NewGuid(),
            Name = "alpha-bucket",
            CorsRulesJson = BucketCorsEvaluator.SerializeAndValidate([
                new BucketCorsRule(["https://app.example.com"], ["GET", "PUT"], ["*"], ["ETag"], 3600)
            ], out _)
        };
        var bucketB = new Bucket { Id = Guid.NewGuid(), Name = "beta-bucket" };
        db.Buckets.AddRange(bucketA, bucketB);
        await db.SaveChangesAsync();

        var v1Obj = await storage.PutAsync("alpha-bucket", "a.txt", "text/plain", new MemoryStream("v1"u8.ToArray()), CancellationToken.None);
        var v1Id = v1Obj.CurrentVersionId!.Value;
        await storage.PutAsync("alpha-bucket", "a.txt", "text/plain", new MemoryStream("v2"u8.ToArray()), CancellationToken.None);
        await storage.PutAsync("alpha-bucket", "b.txt", "text/plain", new MemoryStream("b"u8.ToArray()), CancellationToken.None);
        await storage.PutAsync("alpha-bucket", "c.txt", "text/plain", new MemoryStream("c"u8.ToArray()), CancellationToken.None);

        // Create a scoped key with access ONLY to alpha-bucket
        var scoped = await apiKeyService.CreateAsync(
            new CreateApiKeyInput("alpha-only", null, false, ApiKeyPermission.ReadOnly, [new(bucketA.Id, ApiKeyPermission.ReadOnly)], null),
            "admin",
            CancellationToken.None);
        using var services = BuildS3Services();

        // ListBuckets returns ONLY authorized buckets for scoped key
        var listBucketsCtrl = SignedHeaderController(services, scoped.ApiKey!.AccessKey, scoped.PlaintextSecret!, "GET", "/");
        var listBucketsRes = Assert.IsType<ContentResult>(await listBucketsCtrl.ListBucketsOrPortal(CancellationToken.None));
        var bucketNames = XDocument.Parse(listBucketsRes.Content!).Descendants().Where(x => x.Name.LocalName == "Name").Select(x => x.Value).ToList();
        Assert.Equal(["alpha-bucket"], bucketNames);

        // CORS preflight succeeds for allowed origin and rejects disallowed origin
        var corsOk = SignedHeaderController(services, AccessKey, SecretKey, "OPTIONS", "/alpha-bucket/a.txt", headers: new()
        {
            ["Origin"] = "https://app.example.com",
            ["Access-Control-Request-Method"] = "PUT",
            ["Access-Control-Request-Headers"] = "x-amz-date"
        });
        Assert.IsType<OkResult>(await corsOk.CorsPreflight("alpha-bucket", "a.txt", CancellationToken.None));
        Assert.Equal("https://app.example.com", corsOk.Response.Headers.AccessControlAllowOrigin.ToString());

        var corsDeny = SignedHeaderController(services, AccessKey, SecretKey, "OPTIONS", "/alpha-bucket/a.txt", headers: new()
        {
            ["Origin"] = "https://evil.example.com",
            ["Access-Control-Request-Method"] = "PUT"
        });
        Assert.Equal(403, Assert.IsType<ContentResult>(await corsDeny.CorsPreflight("alpha-bucket", "a.txt", CancellationToken.None)).StatusCode);

        // SQL-side ListObjects pagination (max-keys=2 -> continuation-token)
        var page1Ctrl = SignedHeaderController(services, AccessKey, SecretKey, "GET", "/alpha-bucket", query: "?list-type=2&max-keys=2");
        var page1Doc = XDocument.Parse(Assert.IsType<ContentResult>(await page1Ctrl.ListObjects("alpha-bucket", CancellationToken.None)).Content!);
        Assert.Equal("true", page1Doc.Descendants().First(x => x.Name.LocalName == "IsTruncated").Value);
        var nextToken = page1Doc.Descendants().First(x => x.Name.LocalName == "NextContinuationToken").Value;
        Assert.Equal("b.txt", nextToken);

        var page2Ctrl = SignedHeaderController(services, AccessKey, SecretKey, "GET", "/alpha-bucket", query: $"?list-type=2&max-keys=2&continuation-token={nextToken}");
        var page2Doc = XDocument.Parse(Assert.IsType<ContentResult>(await page2Ctrl.ListObjects("alpha-bucket", CancellationToken.None)).Content!);
        Assert.Equal(["c.txt"], page2Doc.Descendants().Where(x => x.Name.LocalName == "Key").Select(x => x.Value).ToList());

        // ListObjectVersions + GetObject by versionId
        var versionsCtrl = SignedHeaderController(services, AccessKey, SecretKey, "GET", "/alpha-bucket", query: "?versions&prefix=a.txt");
        var versionsDoc = XDocument.Parse(Assert.IsType<ContentResult>(await versionsCtrl.ListObjects("alpha-bucket", CancellationToken.None)).Content!);
        Assert.Equal(2, versionsDoc.Descendants().Count(x => x.Name.LocalName == "Version"));

        var getV1Ctrl = SignedHeaderController(services, AccessKey, SecretKey, "GET", "/alpha-bucket/a.txt", query: $"?versionId={v1Id:D}");
        var getV1Res = Assert.IsType<FileStreamResult>(await getV1Ctrl.GetObject("alpha-bucket", "a.txt", CancellationToken.None));
        using (var reader = new StreamReader(getV1Res.FileStream))
            Assert.Equal("v1", await reader.ReadToEndAsync());

        // DeleteBucket rejects non-empty bucket (409) and deletes empty bucket (204)
        var delNonEmpty = SignedHeaderController(services, AccessKey, SecretKey, "DELETE", "/alpha-bucket");
        Assert.Equal(409, Assert.IsType<ContentResult>(await delNonEmpty.DeleteBucket("alpha-bucket", CancellationToken.None)).StatusCode);

        var delEmpty = SignedHeaderController(services, AccessKey, SecretKey, "DELETE", "/beta-bucket");
        Assert.IsType<NoContentResult>(await delEmpty.DeleteBucket("beta-bucket", CancellationToken.None));
        Assert.False(await db.Buckets.AnyAsync(x => x.Name == "beta-bucket"));
    }

    [Fact]
    public async Task WormComplianceLockCannotBeRemovedEarlyWhileGovernanceAllowsAdminOverrideAndUsedBytesTracksAccurately()
    {
        var bucket = new Bucket { Id = Guid.NewGuid(), Name = "worm-bucket" };
        db.Buckets.Add(bucket);
        await db.SaveChangesAsync();

        var obj = await storage.PutAsync("worm-bucket", "ledger.csv", "text/csv", new MemoryStream("row1,100"u8.ToArray()), CancellationToken.None);
        var updatedBucket = await db.Buckets.AsNoTracking().SingleAsync(x => x.Id == bucket.Id);
        Assert.Equal(8, updatedBucket.UsedBytes);

        // Governance lock blocks delete, but Admin can remove it with reason
        Assert.True(await storage.SetObjectLockAsync(bucket.Id, obj.Id, ObjectLockMode.Governance, DateTime.UtcNow.AddDays(5), "Hold", CancellationToken.None));
        await Assert.ThrowsAsync<StorageObjectProtectedException>(() => storage.DeleteAsync("worm-bucket", "ledger.csv", CancellationToken.None));
        Assert.True(await storage.SetObjectLockAsync(bucket.Id, obj.Id, ObjectLockMode.None, null, "Approved override", CancellationToken.None));

        // Compliance lock blocks delete AND cannot be shortened or removed early even by Admin
        var retainUntil = DateTime.UtcNow.AddDays(30);
        Assert.True(await storage.SetObjectLockAsync(bucket.Id, obj.Id, ObjectLockMode.Compliance, retainUntil, "Regulatory WORM", CancellationToken.None));
        await Assert.ThrowsAsync<StorageObjectProtectedException>(() => storage.DeleteAsync("worm-bucket", "ledger.csv", CancellationToken.None));
        await Assert.ThrowsAsync<StorageProtectionConflictException>(() =>
            storage.SetObjectLockAsync(bucket.Id, obj.Id, ObjectLockMode.None, null, "Try remove", CancellationToken.None));
        await Assert.ThrowsAsync<StorageProtectionConflictException>(() =>
            storage.SetObjectLockAsync(bucket.Id, obj.Id, ObjectLockMode.Compliance, DateTime.UtcNow.AddDays(10), "Try shorten", CancellationToken.None));

        // Extending Compliance lock forward IS allowed
        Assert.True(await storage.SetObjectLockAsync(bucket.Id, obj.Id, ObjectLockMode.Compliance, DateTime.UtcNow.AddDays(60), "Extend retention", CancellationToken.None));
    }

    [Fact]
    public async Task IntegrityScrubberPrometheusMetricsAlertWebhookHmacAndDrReadinessWork()
    {
        var bucket = new Bucket { Id = Guid.NewGuid(), Name = "scrub-bucket", QuotaBytes = 10_000 };
        db.Buckets.Add(bucket);
        await db.SaveChangesAsync();

        var obj = await storage.PutAsync("scrub-bucket", "important.dat", "application/octet-stream", new MemoryStream("verified-bytes"u8.ToArray()), CancellationToken.None);
        var location = await db.ObjectVersionStorageLocations.SingleAsync(x => x.ObjectVersionId == obj.CurrentVersionId);

        var services = new ServiceCollection();
        services.AddSingleton(db);
        services.AddSingleton<IObjectStorage>(objectStorage);
        services.AddSingleton<IStorageService>(storage);
        using var provider = services.BuildServiceProvider();

        var scrubber = new IntegrityScrubberRunner(
            provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new IntegrityScrubOptions { Enabled = true, BatchSize = 50 }),
            NullLogger<IntegrityScrubberRunner>.Instance);

        // 1. Clean scrub passes with 0 issues
        var cleanRun = await scrubber.RunAsync(CancellationToken.None);
        Assert.Equal("Succeeded", cleanRun.Status);
        Assert.Equal(1, cleanRun.BlobsChecked);
        Assert.Equal(0, cleanRun.IssuesFound);

        // 2. Simulate silent bit-rot corruption in storage -> scrubber detects HashMismatch
        objectStorage.Files[location.PhysicalPath] = "CORRUPTED-BYTE"u8.ToArray();
        var corruptRun = await scrubber.RunAsync(CancellationToken.None);
        Assert.Equal("IssuesDetected", corruptRun.Status);
        Assert.Equal(1, corruptRun.IssuesFound);
        var issue = await db.IntegrityScrubIssues.SingleAsync(x => x.ResolvedUtc == null);
        Assert.Equal("HashMismatch", issue.IssueType);

        // 3. Prometheus metrics include bucket usage, quota, and unresolved integrity issue
        var diskGuard = new DiskSpaceGuard(new FakeVolumeReader(100_000_000_000, 50_000_000_000), Options.Create(new DiskSpaceOptions()));
        var exporter = new PrometheusMetricsExporter(db, diskGuard);
        var metrics = await exporter.RenderAsync(CancellationToken.None);
        Assert.Contains("eazystorage_bucket_used_bytes{bucket=\"scrub-bucket\"} 14", metrics);
        Assert.Contains("eazystorage_bucket_quota_bytes{bucket=\"scrub-bucket\"} 10000", metrics);
        Assert.Contains("eazystorage_integrity_issues_unresolved_total 1", metrics);

        // 4. DR Readiness reports Degraded due to unresolved integrity issue; Manifest exports safely without secrets
        var encryption = new BlobEncryptionService(Options.Create(new BlobEncryptionOptions()));
        var dr = new DisasterRecoveryService(db, new FakeWebHostEnvironment(), config, diskGuard, encryption);
        var readiness = await dr.GetReadinessAsync(CancellationToken.None);
        Assert.Equal("Degraded", readiness.OverallStatus);
        Assert.Equal(1, readiness.UnresolvedIntegrityIssues);

        var manifest = await dr.ExportManifestAsync(CancellationToken.None);
        Assert.Equal(1, manifest.TotalBuckets);
        Assert.Equal(14, manifest.TotalUsedBytes);

        // 5. Repair blob -> next scrub resolves issue automatically
        objectStorage.Files[location.PhysicalPath] = "verified-bytes"u8.ToArray();
        var healedRun = await scrubber.RunAsync(CancellationToken.None);
        Assert.Equal("Succeeded", healedRun.Status);
        Assert.Equal(0, await db.IntegrityScrubIssues.CountAsync(x => x.ResolvedUtc == null));

        // 6. Webhook HMAC signing is deterministic
        var sig = AlertWebhookService.ComputeHmacSha256("webhook-secret", "{\"event\":\"test\"}");
        Assert.Equal(64, sig.Length);
        Assert.Equal(sig, AlertWebhookService.ComputeHmacSha256("webhook-secret", "{\"event\":\"test\"}"));
    }

    private ServiceProvider BuildS3Services()
    {
        var services = new ServiceCollection();
        services.AddSingleton(db);
        services.AddSingleton(config);
        services.AddSingleton(dataProtection);
        services.AddSingleton<IStorageService>(storage);
        services.AddSingleton<IAuditLogWriter>(audit);
        services.AddSingleton<IApiKeyService>(apiKeyService);
        return services.BuildServiceProvider();
    }

    private S3ProtocolController SignedHeaderController(
        IServiceProvider services,
        string accessKey,
        string secretKey,
        string method,
        string path,
        string body = "",
        string query = "",
        Dictionary<string, string>? headers = null,
        DateTimeOffset? timestampOverride = null,
        string? overrideContentSha256 = null)
    {
        var controller = new S3ProtocolController(objectStorage, config)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { RequestServices = services }
            }
        };
        var request = controller.Request;
        request.Method = method;
        request.Path = path;
        request.Host = new HostString("localhost");
        request.QueryString = new QueryString(query);
        request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        if (headers is not null)
        {
            foreach (var pair in headers)
                request.Headers[pair.Key] = pair.Value;
        }

        var now = (timestampOverride ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var date = now.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var day = date[..8];
        var hash = overrideContentSha256 ?? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body))).ToLowerInvariant();
        request.Headers["x-amz-date"] = date;
        request.Headers["x-amz-content-sha256"] = hash;

        var names = request.Headers.Keys
            .Where(x => !x.Equals("Host", StringComparison.OrdinalIgnoreCase))
            .Select(x => x.ToLowerInvariant())
            .Append("host")
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToArray();
        var canonicalHeaders = string.Concat(names.Select(x =>
            x + ":" + (x == "host"
                ? "localhost"
                : string.Join(' ', request.Headers[x].ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))) + "\n"));
        var canonicalQuery = string.Join('&', request.Query
            .SelectMany(x => x.Value.Select(v => (Key: Uri.EscapeDataString(x.Key), Value: Uri.EscapeDataString(v ?? ""))))
            .OrderBy(x => x.Key, StringComparer.Ordinal)
            .ThenBy(x => x.Value, StringComparer.Ordinal)
            .Select(x => x.Key + "=" + x.Value));
        var signedNames = string.Join(';', names);
        var canonical = string.Join('\n',
            method,
            string.Join('/', path.Split('/').Select(Uri.EscapeDataString)),
            canonicalQuery,
            canonicalHeaders,
            signedNames,
            hash);
        var scope = day + "/us-east-1/s3/aws4_request";
        var toSign = string.Join('\n',
            "AWS4-HMAC-SHA256",
            date,
            scope,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant());

        var signingKey = DeriveTestSigningKey(secretKey, day, "us-east-1", "s3");
        var sig = Convert.ToHexString(HMACSHA256.HashData(signingKey, Encoding.UTF8.GetBytes(toSign))).ToLowerInvariant();
        request.Headers.Authorization = $"AWS4-HMAC-SHA256 Credential={accessKey}/{scope}, SignedHeaders={signedNames}, Signature={sig}";
        return controller;
    }

    private S3ProtocolController PresignedController(
        IServiceProvider services,
        string accessKey,
        string secretKey,
        string method,
        string path,
        DateTimeOffset signedAt,
        int expiresSeconds)
    {
        var utc = signedAt.ToUniversalTime();
        var date = utc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var day = date[..8];
        var scope = $"{day}/us-east-1/s3/aws4_request";
        var queryParams = new List<(string Key, string Value)>
        {
            ("X-Amz-Algorithm", "AWS4-HMAC-SHA256"),
            ("X-Amz-Credential", $"{accessKey}/{scope}"),
            ("X-Amz-Date", date),
            ("X-Amz-Expires", expiresSeconds.ToString(CultureInfo.InvariantCulture)),
            ("X-Amz-SignedHeaders", "host")
        };

        var canonicalQuery = string.Join('&', queryParams
            .Select(x => (Key: Uri.EscapeDataString(x.Key), Value: Uri.EscapeDataString(x.Value)))
            .OrderBy(x => x.Key, StringComparer.Ordinal)
            .ThenBy(x => x.Value, StringComparer.Ordinal)
            .Select(x => $"{x.Key}={x.Value}"));
        var canonical = string.Join('\n',
            method,
            string.Join('/', path.Split('/').Select(Uri.EscapeDataString)),
            canonicalQuery,
            "host:localhost\n",
            "host",
            "UNSIGNED-PAYLOAD");
        var toSign = string.Join('\n',
            "AWS4-HMAC-SHA256",
            date,
            scope,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant());
        var signingKey = DeriveTestSigningKey(secretKey, day, "us-east-1", "s3");
        var sig = Convert.ToHexString(HMACSHA256.HashData(signingKey, Encoding.UTF8.GetBytes(toSign))).ToLowerInvariant();

        var controller = new S3ProtocolController(objectStorage, config)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { RequestServices = services }
            }
        };
        controller.Request.Method = method;
        controller.Request.Path = path;
        controller.Request.Host = new HostString("localhost");
        controller.Request.QueryString = new QueryString("?" + canonicalQuery + "&X-Amz-Signature=" + sig);
        return controller;
    }

    private static byte[] DeriveTestSigningKey(string secret, string date, string region, string service)
    {
        static byte[] H(byte[] k, string text) => HMACSHA256.HashData(k, Encoding.UTF8.GetBytes(text));
        return H(H(H(H(Encoding.UTF8.GetBytes("AWS4" + secret), date), region), service), "aws4_request");
    }

    private sealed class FakeVolumeReader(long total, long available) : IStorageVolumeReader
    {
        public StorageVolumeCapacity Read() => new("test-vol", total, available);
    }

    private sealed class FakeWebHostEnvironment : IWebHostEnvironment
    {
        public string WebRootPath { get; set; } = Path.GetTempPath();
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ApplicationName { get; set; } = "EazyStorage.Tests";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public string EnvironmentName { get; set; } = Environments.Development;
    }
}
