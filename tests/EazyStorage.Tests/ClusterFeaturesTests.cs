using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using EazyStorage.Infrastructure.Data;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Areas.S3API;
using EazyStorage.Service.Authentication;
using EazyStorage.Service.Cluster;
using EazyStorage.Service.Configuration;
using EazyStorage.Service.Core.Interfaces;
using EazyStorage.Service.Core.Models;
using EazyStorage.Service.Core.Services;
using EazyStorage.Service.Operations;
using EazyStorage.Service.Storage;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace EazyStorage.Tests;

public sealed class ClusterFeaturesTests : IAsyncLifetime
{
    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly DbContextOptions<StorageDbContext> dbOptions;
    private readonly InMemoryClusterNetwork network = new();

    public ClusterFeaturesTests()
    {
        dbOptions = new DbContextOptionsBuilder<StorageDbContext>()
            .UseSqlite(connection)
            .Options;
    }

    public async Task InitializeAsync()
    {
        await connection.OpenAsync();
        await using var db = CreateDb();
        await db.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        await connection.DisposeAsync();
    }

    [Fact]
    public void HmacAuthenticatorSignsVerifiesAndRejectsTamperedOrExpiredRequests()
    {
        const string secret = "super-secret-cluster-key-1234567890";
        var now = new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
        using var outbound = new HttpRequestMessage(HttpMethod.Put, "http://192.168.10.12:8080/internal/cluster/blobs/raw?path=Buckets/a/b");
        ClusterHmacAuthenticator.SignRequest(outbound, "node-1", secret, now);

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Method = "PUT";
        httpContext.Request.Path = "/internal/cluster/blobs/raw";
        httpContext.Request.QueryString = new QueryString("?path=Buckets/a/b");
        foreach (var header in outbound.Headers)
            httpContext.Request.Headers[header.Key] = header.Value.ToArray();

        Assert.True(ClusterHmacAuthenticator.VerifyRequest(httpContext.Request, secret, out var sender, out _, now));
        Assert.Equal("node-1", sender);

        // Expired (> 5 min skew)
        Assert.False(ClusterHmacAuthenticator.VerifyRequest(httpContext.Request, secret, out _, out _, now.AddMinutes(6)));

        // Wrong secret
        Assert.False(ClusterHmacAuthenticator.VerifyRequest(httpContext.Request, "wrong-secret", out _, out _, now));

        // Tampered path
        httpContext.Request.QueryString = new QueryString("?path=Buckets/a/other");
        Assert.False(ClusterHmacAuthenticator.VerifyRequest(httpContext.Request, secret, out _, out _, now));
    }

    [Fact]
    public async Task NodeIdentityStorePersistsInstanceIdAndRejectsDuplicateNodeIdOnDifferentVolume()
    {
        var dirA = Path.Combine(Path.GetTempPath(), "eazystorage-node-a-" + Guid.NewGuid().ToString("N"));
        var dirB = Path.Combine(Path.GetTempPath(), "eazystorage-node-b-" + Guid.NewGuid().ToString("N"));
        try
        {
            var storeA = new NodeIdentityStore(dirA);
            var id1 = storeA.GetOrCreateInstanceId();
            var id2 = new NodeIdentityStore(dirA).GetOrCreateInstanceId();
            Assert.Equal(id1, id2);

            var servicesA = BuildScopeFactory("node-1");
            var diskGuard = CreateDiskGuard();
            var opts = Options.Create(new ClusterOptions
            {
                Enabled = true,
                NodeId = "node-1",
                AdvertiseEndpoint = "http://10.0.0.1:8080",
                SharedSecret = "secret"
            });

            var membershipA = new ClusterMembershipService(servicesA, opts, storeA, diskGuard, NullLogger<ClusterMembershipService>.Instance);
            await membershipA.RegisterAndValidateLocalNodeAsync(CancellationToken.None);

            // Re-registering same volume succeeds
            await membershipA.RegisterAndValidateLocalNodeAsync(CancellationToken.None);

            // Second volume trying to claim node-1 fails fast
            var storeB = new NodeIdentityStore(dirB);
            var membershipB = new ClusterMembershipService(servicesA, opts, storeB, diskGuard, NullLogger<ClusterMembershipService>.Instance);
            await Assert.ThrowsAsync<InvalidOperationException>(() => membershipB.RegisterAndValidateLocalNodeAsync(CancellationToken.None));
        }
        finally
        {
            if (Directory.Exists(dirA)) Directory.Delete(dirA, recursive: true);
            if (Directory.Exists(dirB)) Directory.Delete(dirB, recursive: true);
        }
    }

    [Fact]
    public async Task SingleNodeRebindsStaleVolumeIdentityButRejectsActiveOrMultiNodeConflict()
    {
        var dirA = Path.Combine(Path.GetTempPath(), "eazystorage-single-a-" + Guid.NewGuid().ToString("N"));
        var dirB = Path.Combine(Path.GetTempPath(), "eazystorage-single-b-" + Guid.NewGuid().ToString("N"));
        var dirC = Path.Combine(Path.GetTempPath(), "eazystorage-single-c-" + Guid.NewGuid().ToString("N"));
        try
        {
            var scopeFactory = BuildScopeFactory("node-1");
            var diskGuard = CreateDiskGuard();
            var singleNodeOpts = Options.Create(new ClusterOptions { Enabled = false, NodeId = "node-1" });

            var storeA = new NodeIdentityStore(dirA);
            var membershipA = new ClusterMembershipService(scopeFactory, singleNodeOpts, storeA, diskGuard, NullLogger<ClusterMembershipService>.Instance);
            await membershipA.RegisterAndValidateLocalNodeAsync(CancellationToken.None);

            // While node-1 heartbeat is still fresh, a different volume is rejected even in single-node mode
            var storeB = new NodeIdentityStore(dirB);
            var membershipB = new ClusterMembershipService(scopeFactory, singleNodeOpts, storeB, diskGuard, NullLogger<ClusterMembershipService>.Instance);
            await Assert.ThrowsAsync<InvalidOperationException>(() => membershipB.RegisterAndValidateLocalNodeAsync(CancellationToken.None));

            // Once heartbeat becomes stale (e.g., DB restored or container recreated), single-node rebinds automatically
            await using (var db = CreateDb())
            {
                await db.ClusterNodes.Where(x => x.NodeId == "node-1")
                    .ExecuteUpdateAsync(u => u.SetProperty(x => x.LastHeartbeatUtc, DateTime.UtcNow.AddMinutes(-5)));
            }

            await membershipB.RegisterAndValidateLocalNodeAsync(CancellationToken.None);
            await using (var db = CreateDb())
            {
                var node = await db.ClusterNodes.SingleAsync(x => x.NodeId == "node-1");
                Assert.Equal(storeB.GetOrCreateInstanceId(), node.InstanceId);
            }

            // If multiple nodes exist in ClusterNodes, stale rebind is still refused
            await using (var db = CreateDb())
            {
                db.ClusterNodes.Add(new ClusterNode
                {
                    Id = Guid.NewGuid(),
                    NodeId = "node-2",
                    InstanceId = Guid.NewGuid(),
                    AdvertiseEndpoint = "http://10.0.0.2:8080",
                    FailureDomain = "default",
                    Status = ClusterNodeStatus.Healthy,
                    JoinedUtc = DateTime.UtcNow.AddHours(-1),
                    LastHeartbeatUtc = DateTime.UtcNow
                });
                await db.ClusterNodes.Where(x => x.NodeId == "node-1")
                    .ExecuteUpdateAsync(u => u.SetProperty(x => x.LastHeartbeatUtc, DateTime.UtcNow.AddMinutes(-5)));
                await db.SaveChangesAsync();
            }

            var storeC = new NodeIdentityStore(dirC);
            var membershipC = new ClusterMembershipService(scopeFactory, singleNodeOpts, storeC, diskGuard, NullLogger<ClusterMembershipService>.Instance);
            await Assert.ThrowsAsync<InvalidOperationException>(() => membershipC.RegisterAndValidateLocalNodeAsync(CancellationToken.None));
        }
        finally
        {
            if (Directory.Exists(dirA)) Directory.Delete(dirA, recursive: true);
            if (Directory.Exists(dirB)) Directory.Delete(dirB, recursive: true);
            if (Directory.Exists(dirC)) Directory.Delete(dirC, recursive: true);
        }
    }

    [Fact]
    public async Task DatabaseXmlRepositoryPersistsKeysAndImportsLegacyFileKeysSeamlessly()
    {
        var legacyDir = Path.Combine(Path.GetTempPath(), "eazystorage-dp-legacy-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(legacyDir);
        try
        {
            // Simulate legacy single-node DataProtection key on local disk
            var legacyServices = new ServiceCollection();
            legacyServices.AddDataProtection()
                .SetApplicationName("EazyStorage")
                .PersistKeysToFileSystem(new DirectoryInfo(legacyDir));
            await using var legacyProvider = legacyServices.BuildServiceProvider();
            var legacyProtector = legacyProvider.GetRequiredService<IDataProtectionProvider>().CreateProtector("EazyStorage.ApiKeys.v1");
            var protectedSecret = legacyProtector.Protect("LEGACY_S3_SECRET_KEY_VALUE");

            // Upgrade: import legacy XML keys into DB
            await using (var db = CreateDb())
            {
                var imported = await DataProtectionKeyMigrator.ImportLegacyFileKeysAsync(db, legacyDir);
                Assert.True(imported >= 1);
                // Re-running import is idempotent
                Assert.Equal(0, await DataProtectionKeyMigrator.ImportLegacyFileKeysAsync(db, legacyDir));
            }

            // New cluster node reading ONLY from DB can decrypt the legacy secret
            var clusterServices = new ServiceCollection();
            clusterServices.AddSingleton(dbOptions);
            clusterServices.AddScoped(_ => CreateDb());
            clusterServices.AddLogging();
            clusterServices.AddSingleton<DatabaseXmlRepository>();
            clusterServices.AddDataProtection().SetApplicationName("EazyStorage");
            clusterServices.AddOptions<KeyManagementOptions>()
                .Configure<DatabaseXmlRepository>((opts, repo) => opts.XmlRepository = repo);
            await using var clusterProvider = clusterServices.BuildServiceProvider();

            var dbProtector = clusterProvider.GetRequiredService<IDataProtectionProvider>().CreateProtector("EazyStorage.ApiKeys.v1");
            Assert.Equal("LEGACY_S3_SECRET_KEY_VALUE", dbProtector.Unprotect(protectedSecret));
        }
        finally
        {
            if (Directory.Exists(legacyDir)) Directory.Delete(legacyDir, recursive: true);
        }
    }

    [Fact]
    public async Task ClusterLeaseServiceProvidesMutualExclusionExpiryTakeoverAndRelease()
    {
        var lease1 = new ClusterLeaseService(BuildScopeFactory("node-1"), Options.Create(new ClusterOptions { NodeId = "node-1" }));
        var lease2 = new ClusterLeaseService(BuildScopeFactory("node-2"), Options.Create(new ClusterOptions { NodeId = "node-2" }));

        var handle1 = await lease1.TryAcquireAsync("test-lease", TimeSpan.FromMinutes(2), CancellationToken.None);
        Assert.NotNull(handle1);

        // Node 2 cannot steal active lease
        Assert.Null(await lease2.TryAcquireAsync("test-lease", TimeSpan.FromMinutes(2), CancellationToken.None));

        // After Node 1 releases, Node 2 acquires immediately
        await lease1.ReleaseAsync(handle1!, CancellationToken.None);
        var handle2 = await lease2.TryAcquireAsync("test-lease", TimeSpan.FromMinutes(2), CancellationToken.None);
        Assert.NotNull(handle2);
        Assert.Equal("node-2", handle2!.OwnerNodeId);

        // Force expiry in DB and verify Node 1 can take over
        await using (var db = CreateDb())
        {
            await db.ClusterLeases.Where(x => x.Name == "test-lease")
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.ExpiresUtc, DateTime.UtcNow.AddSeconds(-5)));
        }

        var takeover = await lease1.TryAcquireAsync("test-lease", TimeSpan.FromMinutes(2), CancellationToken.None);
        Assert.NotNull(takeover);
        Assert.Equal("node-1", takeover!.OwnerNodeId);
    }

    [Fact]
    public async Task ClusterBlobRouterReplicatesWritesHandlesDegradedQuorumAndFailsBelowQuorum()
    {
        await SeedThreeNodeClusterAsync(desiredReplicas: 3, minQuorum: 2);
        await SeedBucketAsync("replicated");

        var node1Storage = network.GetStorage("node-1");
        var node2Storage = network.GetStorage("node-2");
        var node3Storage = network.GetStorage("node-3");

        // 1. All 3 nodes healthy -> R=3 write succeeds on all 3 nodes
        await using (var db = CreateDb())
        {
            var svc = CreateStorageService(db, "node-1");
            await using var payload = new MemoryStream(Encoding.UTF8.GetBytes("hello-3-nodes"));
            var obj = await svc.PutAsync("replicated", "docs/a.txt", "text/plain", payload, CancellationToken.None);

            var locations = await db.ObjectVersionStorageLocations
                .Where(x => x.ObjectVersionId == obj.CurrentVersionId)
                .OrderBy(x => x.NodeId)
                .ToListAsync();
            Assert.Equal(3, locations.Count);
            Assert.Equal(["node-1", "node-2", "node-3"], locations.Select(x => x.NodeId).ToArray());
            Assert.True(await node1Storage.ExistsAsync(locations[0].PhysicalPath, CancellationToken.None));
            Assert.True(await node2Storage.ExistsAsync(locations[0].PhysicalPath, CancellationToken.None));
            Assert.True(await node3Storage.ExistsAsync(locations[0].PhysicalPath, CancellationToken.None));
        }

        // 2. Take node-3 offline -> degraded write (2/3 >= W=2) still succeeds
        network.SetOffline("node-3", true);
        await SetNodeStatusInDbAsync("node-3", ClusterNodeStatus.Offline);

        await using (var db = CreateDb())
        {
            var svc = CreateStorageService(db, "node-1");
            await using var payload = new MemoryStream(Encoding.UTF8.GetBytes("degraded-2-of-3"));
            var obj = await svc.PutAsync("replicated", "docs/b.txt", "text/plain", payload, CancellationToken.None);

            var locations = await db.ObjectVersionStorageLocations
                .Where(x => x.ObjectVersionId == obj.CurrentVersionId)
                .ToListAsync();
            Assert.Equal(2, locations.Count);
            Assert.DoesNotContain(locations, x => x.NodeId == "node-3");
        }

        // 3. Take node-2 offline too -> 1/3 < W=2 -> throws InsufficientReplicasException
        network.SetOffline("node-2", true);
        await SetNodeStatusInDbAsync("node-2", ClusterNodeStatus.Offline);

        await using (var db = CreateDb())
        {
            var svc = CreateStorageService(db, "node-1");
            await using var payload = new MemoryStream(Encoding.UTF8.GetBytes("should-fail-quorum"));
            await Assert.ThrowsAsync<InsufficientReplicasException>(() =>
                svc.PutAsync("replicated", "docs/c.txt", "text/plain", payload, CancellationToken.None));
            Assert.False(await db.Objects.AnyAsync(x => x.Key == "docs/c.txt"));
        }
    }

    [Fact]
    public async Task ClusterBlobRouterPrefersLocalReadAndFailsOverToHealthyPeer()
    {
        await SeedThreeNodeClusterAsync(desiredReplicas: 3, minQuorum: 2);
        await SeedBucketAsync("reads");

        // Write from node-1 (replicates to node-1, node-2, node-3)
        ObjectVersion version;
        await using (var db = CreateDb())
        {
            var svc = CreateStorageService(db, "node-1");
            await using var payload = new MemoryStream(Encoding.UTF8.GetBytes("failover-payload"));
            var stored = await svc.PutAsync("reads", "file.txt", "text/plain", payload, CancellationToken.None);
            version = (await svc.GetAsync("reads", "file.txt", CancellationToken.None))!.CurrentVersion!;
        }

        var path = version.StorageLocations.First().PhysicalPath;
        // Delete local copy on node-1 and take node-2 offline -> node-1 must transparently read from node-3!
        await network.GetStorage("node-1").DeleteAsync(path, CancellationToken.None);
        network.SetOffline("node-2", true);

        await using (var db = CreateDb())
        {
            var router = CreateRouter(db, "node-1");
            var loaded = await db.ObjectVersions.Include(x => x.StorageLocations).SingleAsync(x => x.Id == version.Id);
            await using var stream = await router.OpenReadAsync(loaded, CancellationToken.None);
            Assert.NotNull(stream);
            using var reader = new StreamReader(stream!);
            Assert.Equal("failover-payload", await reader.ReadToEndAsync());
        }
    }

    [Fact]
    public async Task ReplicationHealerPerformsOneToThreeBackfillCorruptSelfHealAndNodeDrain()
    {
        // Day 1: single node-1 with R=1, W=1
        await SeedNodesAsync([("node-1", "rack-a")]);
        await SeedPolicyAsync(desiredReplicas: 1, minQuorum: 1);
        await SeedBucketAsync("history");

        Guid versionId;
        string blobPath;
        await using (var db = CreateDb())
        {
            var svc = CreateStorageService(db, "node-1");
            await using var payload = new MemoryStream(Encoding.UTF8.GetBytes("historical-month-1-blob"));
            var obj = await svc.PutAsync("history", "legacy.bin", "application/octet-stream", payload, CancellationToken.None);
            versionId = obj.CurrentVersionId!.Value;
            blobPath = (await db.ObjectVersionStorageLocations.SingleAsync(x => x.ObjectVersionId == versionId)).PhysicalPath;
        }

        // Month 7: add node-2 and node-3, raise policy to R=3, W=2
        await SeedNodesAsync([("node-2", "rack-b"), ("node-3", "rack-c")]);
        await SeedPolicyAsync(desiredReplicas: 3, minQuorum: 2);

        var healer = CreateHealer("node-1");
        var backfillResult = await healer.RunOnceAsync();
        Assert.Equal(2, backfillResult.ReplicasCreated);

        await using (var db = CreateDb())
        {
            var locs = await db.ObjectVersionStorageLocations.Where(x => x.ObjectVersionId == versionId).ToListAsync();
            Assert.Equal(3, locs.Count);
            Assert.All(locs, l => Assert.Equal(BlobReplicaState.Committed, l.ReplicaState));
            Assert.True(await network.GetStorage("node-2").ExistsAsync(blobPath, CancellationToken.None));
            Assert.True(await network.GetStorage("node-3").ExistsAsync(blobPath, CancellationToken.None));
        }

        // Corrupt node-2 local file -> run node-local scrubber on node-2 -> healer auto-repairs node-2!
        network.GetStorage("node-2").Files[blobPath] = Encoding.UTF8.GetBytes("corrupted-bit-rot");
        var scrubberNode2 = new IntegrityScrubberRunner(
            BuildScopeFactory("node-2"),
            Options.Create(new IntegrityScrubOptions { Enabled = true, BatchSize = 50 }),
            NullLogger<IntegrityScrubberRunner>.Instance,
            Options.Create(new ClusterOptions { Enabled = true, NodeId = "node-2" }));
        var scrubRun = await scrubberNode2.RunAsync(CancellationToken.None);
        Assert.Equal(1, scrubRun.IssuesFound);

        await using (var db = CreateDb())
        {
            var loc2 = await db.ObjectVersionStorageLocations.SingleAsync(x => x.ObjectVersionId == versionId && x.NodeId == "node-2");
            Assert.Equal(BlobReplicaState.Corrupt, loc2.ReplicaState);
        }

        var selfHealResult = await healer.RunOnceAsync();
        Assert.Equal(1, selfHealResult.ReplicasCreated);
        Assert.Equal("historical-month-1-blob", Encoding.UTF8.GetString(network.GetStorage("node-2").Files[blobPath]));

        // Add node-4, drain node-3 -> healer evacuates node-3 onto node-4 and removes replica from node-3!
        await SeedNodesAsync([("node-4", "rack-d")]);
        await SetNodeStatusInDbAsync("node-3", ClusterNodeStatus.Draining);

        var drainResult = await healer.RunOnceAsync();
        Assert.Equal(1, drainResult.ReplicasCreated);
        Assert.Equal(1, drainResult.DrainedReplicasRemoved);
        Assert.False(await network.GetStorage("node-3").ExistsAsync(blobPath, CancellationToken.None));
        Assert.True(await network.GetStorage("node-4").ExistsAsync(blobPath, CancellationToken.None));
    }

    [Fact]
    public async Task OfflineNodePurgeQueuesPendingDeletionAndCleansUpAfterRecoveryWithDedupSafety()
    {
        await SeedThreeNodeClusterAsync(desiredReplicas: 3, minQuorum: 2);
        await SeedBucketAsync("gc-bucket");

        Guid objectId;
        string blobPath;
        await using (var db = CreateDb())
        {
            var svc = CreateStorageService(db, "node-1");
            await using var payload = new MemoryStream(Encoding.UTF8.GetBytes("purge-me-offline"));
            var obj = await svc.PutAsync("gc-bucket", "temp.txt", "text/plain", payload, CancellationToken.None);
            objectId = obj.Id;
            blobPath = (await db.ObjectVersionStorageLocations.FirstAsync(x => x.ObjectVersionId == obj.CurrentVersionId)).PhysicalPath;
            await svc.DeleteAsync("gc-bucket", "temp.txt", CancellationToken.None);
        }

        // Take node-3 offline and purge -> succeeds immediately, queues PendingBlobDeletion for node-3
        network.SetOffline("node-3", true);
        await SetNodeStatusInDbAsync("node-3", ClusterNodeStatus.Offline);

        await using (var db = CreateDb())
        {
            var svc = CreateStorageService(db, "node-1");
            var purge = await svc.PurgeWithResultAsync(objectId, DateTime.UtcNow.AddMinutes(1), CancellationToken.None);
            Assert.Equal(1, purge.ObjectsRemoved);
            Assert.False(await network.GetStorage("node-1").ExistsAsync(blobPath, CancellationToken.None));
            Assert.False(await network.GetStorage("node-2").ExistsAsync(blobPath, CancellationToken.None));
            Assert.True(await network.GetStorage("node-3").ExistsAsync(blobPath, CancellationToken.None));

            var pending = await db.PendingBlobDeletions.SingleAsync();
            Assert.Equal("node-3", pending.NodeId);
            Assert.Equal(blobPath, pending.PhysicalPath);
            pending.NextAttemptUtc = DateTime.UtcNow.AddSeconds(-5);
            await db.SaveChangesAsync();
        }

        // Bring node-3 back online -> PendingDeletionRunner removes the file
        network.SetOffline("node-3", false);
        await SetNodeStatusInDbAsync("node-3", ClusterNodeStatus.Healthy);

        var gcRunner = CreatePendingDeletionRunner("node-1");
        var gcResult = await gcRunner.RunOnceAsync();
        Assert.Equal(1, gcResult.DeletedCount);
        Assert.False(await network.GetStorage("node-3").ExistsAsync(blobPath, CancellationToken.None));

        // Dedup safety check: if an active location references the same path on node-3, pending deletion is skipped
        await using (var db = CreateDb())
        {
            var svc = CreateStorageService(db, "node-1");
            await using var payload = new MemoryStream(Encoding.UTF8.GetBytes("re-uploaded-dedup"));
            var obj = await svc.PutAsync("gc-bucket", "keep.txt", "text/plain", payload, CancellationToken.None);
            var keepPath = (await db.ObjectVersionStorageLocations.FirstAsync(x => x.ObjectVersionId == obj.CurrentVersionId)).PhysicalPath;

            db.PendingBlobDeletions.Add(new PendingBlobDeletion
            {
                NodeId = "node-3",
                BucketId = obj.BucketId,
                PhysicalPath = keepPath,
                NextAttemptUtc = DateTime.UtcNow.AddSeconds(-10)
            });
            await db.SaveChangesAsync();

            var safeResult = await gcRunner.RunOnceAsync();
            Assert.Equal(1, safeResult.SkippedReferencedCount);
            Assert.True(await network.GetStorage("node-3").ExistsAsync(keepPath, CancellationToken.None));
        }
    }

    [Fact]
    public async Task CrossNodeMultipartUploadAssemblesPartsAcrossDifferentNodesAndCleansUp()
    {
        await SeedThreeNodeClusterAsync(desiredReplicas: 3, minQuorum: 2);
        await SeedBucketAsync("mp-bucket");
        const string accessKey = "CLUSTER_MP_KEY";
        const string secretKey = "CLUSTER_MP_SECRET_12345";
        var apiKeyService = await SeedApiKeyAsync(accessKey, secretKey);

        // Initiate on node-1
        string uploadId;
        await using (var db = CreateDb())
        {
            var ctrl1 = CreateS3Controller(db, "node-1", apiKeyService, accessKey, secretKey, "POST", "/mp-bucket/large.bin", "?uploads=");
            var initResult = Assert.IsType<ContentResult>(await ctrl1.PostObject("mp-bucket", "large.bin", CancellationToken.None));
            Assert.Equal(StatusCodes.Status200OK, initResult.StatusCode);
            uploadId = XDocument.Parse(initResult.Content!).Root!.Elements().Single(e => e.Name.LocalName == "UploadId").Value;
        }

        // Upload Part 1 to node-1
        var part1Bytes = Encoding.UTF8.GetBytes("PART-ONE-ON-NODE-1|");
        string etag1;
        await using (var db = CreateDb())
        {
            var ctrl1 = CreateS3Controller(db, "node-1", apiKeyService, accessKey, secretKey, "PUT", "/mp-bucket/large.bin", $"?uploadId={uploadId}&partNumber=1", part1Bytes);
            var res1 = Assert.IsType<OkResult>(await ctrl1.PutObject("mp-bucket", "large.bin", CancellationToken.None));
            Assert.Equal(StatusCodes.Status200OK, res1.StatusCode);
            etag1 = ctrl1.Response.Headers.ETag.ToString().Trim('"');
        }

        // Upload Part 2 to node-2
        var part2Bytes = Encoding.UTF8.GetBytes("PART-TWO-ON-NODE-2");
        string etag2;
        await using (var db = CreateDb())
        {
            var ctrl2 = CreateS3Controller(db, "node-2", apiKeyService, accessKey, secretKey, "PUT", "/mp-bucket/large.bin", $"?uploadId={uploadId}&partNumber=2", part2Bytes);
            var res2 = Assert.IsType<OkResult>(await ctrl2.PutObject("mp-bucket", "large.bin", CancellationToken.None));
            Assert.Equal(StatusCodes.Status200OK, res2.StatusCode);
            etag2 = ctrl2.Response.Headers.ETag.ToString().Trim('"');
        }

        // Verify parts are tracked on different nodes
        await using (var db = CreateDb())
        {
            var parts = await db.MultipartUploadParts.OrderBy(x => x.PartNumber).ToListAsync();
            Assert.Equal(["node-1", "node-2"], parts.Select(x => x.NodeId).ToArray());
        }

        // Complete multipart upload on node-3!
        var completeXml = Encoding.UTF8.GetBytes($"""
            <CompleteMultipartUpload>
              <Part><PartNumber>1</PartNumber><ETag>"{etag1}"</ETag></Part>
              <Part><PartNumber>2</PartNumber><ETag>"{etag2}"</ETag></Part>
            </CompleteMultipartUpload>
            """);
        await using (var db = CreateDb())
        {
            var ctrl3 = CreateS3Controller(db, "node-3", apiKeyService, accessKey, secretKey, "POST", "/mp-bucket/large.bin", $"?uploadId={uploadId}", completeXml);
            var completeResult = Assert.IsType<ContentResult>(await ctrl3.PostObject("mp-bucket", "large.bin", CancellationToken.None));
            Assert.Equal(StatusCodes.Status200OK, completeResult.StatusCode);
        }

        // Read assembled object from node-3 and verify transient parts were deleted from node-1 & node-2
        await using (var db = CreateDb())
        {
            var svc = CreateStorageService(db, "node-3");
            var obj = await svc.GetAsync("mp-bucket", "large.bin", CancellationToken.None);
            Assert.NotNull(obj?.CurrentVersion);
            Assert.Equal(3, obj!.CurrentVersion!.StorageLocations.Count);

            var router = CreateRouter(db, "node-3");
            await using var stream = await router.OpenReadAsync(obj.CurrentVersion, CancellationToken.None);
            Assert.NotNull(stream);
            using var reader = new StreamReader(stream!);
            Assert.Equal("PART-ONE-ON-NODE-1|PART-TWO-ON-NODE-2", await reader.ReadToEndAsync());

            Assert.DoesNotContain(network.GetStorage("node-1").Files.Keys, k => k.Contains(".multipart", StringComparison.Ordinal));
            Assert.DoesNotContain(network.GetStorage("node-2").Files.Keys, k => k.Contains(".multipart", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task ClusterManagementServiceGeneratesJoinBundleAndEnforcesSafetyGuards()
    {
        await SeedNodesAsync([("node-1", "rack-a")]);
        await SeedPolicyAsync(desiredReplicas: 1, minQuorum: 1);

        await using var db = CreateDb();
        await db.ClusterNodes.Where(x => x.NodeId == "node-1")
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.AdvertiseEndpoint, "http://192.168.10.11:8080"));
        var audit = new AuditLogWriter(db, new HttpContextAccessor(), NullLogger<AuditLogWriter>.Instance);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:Password"] = "test-pw"
        }).Build();
        var service = new ClusterManagementService(
            db,
            Options.Create(new ClusterOptions
            {
                Enabled = true,
                NodeId = "node-1",
                AdvertiseEndpoint = "http://192.168.10.11:8080",
                SharedSecret = "cluster-secret-xyz"
            }),
            config,
            audit);

        var bundle = await service.CreateJoinTokenAsync(
            new CreateJoinTokenRequest("node-2", "192.168.10.12", "rack-b", 30), "admin", CancellationToken.None);
        Assert.Equal("node-2", bundle.TargetNodeId);
        Assert.Contains("NODE_IP=192.168.10.12", bundle.EnvFileContent, StringComparison.Ordinal);
        Assert.Contains("GALERA_PEERS=192.168.10.11,192.168.10.12", bundle.EnvFileContent, StringComparison.Ordinal);
        Assert.Contains("CLUSTER_SHARED_SECRET=cluster-secret-xyz", bundle.EnvFileContent, StringComparison.Ordinal);

        // Cannot drain the last healthy node
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SetNodeStatusAsync("node-1", ClusterNodeStatus.Draining, "admin", CancellationToken.None));

        // Invalid quorum > replication factor is rejected
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.UpdatePolicyAsync(new ClusterPolicyUpdateRequest(2, 3, 50, 2), "admin", CancellationToken.None));

        var overview = await service.GetOverviewAsync(CancellationToken.None);
        Assert.Single(overview.Nodes);
        Assert.Single(overview.ActiveTokens);
    }

    private StorageDbContext CreateDb() => new(dbOptions);

    private ClusterBlobRouter CreateRouter(StorageDbContext db, string nodeId) => new(
        db,
        network.GetStorage(nodeId),
        network,
        Options.Create(new ClusterOptions { Enabled = true, NodeId = nodeId, SharedSecret = "secret" }),
        NullLogger<ClusterBlobRouter>.Instance);

    private StorageService CreateStorageService(StorageDbContext db, string nodeId) => new(
        db,
        network.GetStorage(nodeId),
        new StorageMutationLock(),
        new StorageOperationContext { Actor = "admin", IsAdministrator = true },
        CreateRouter(db, nodeId));

    private ClusterReplicationHealerRunner CreateHealer(string nodeId) => new(
        BuildScopeFactory(nodeId),
        new ClusterLeaseService(BuildScopeFactory(nodeId), Options.Create(new ClusterOptions { NodeId = nodeId })),
        Options.Create(new ClusterOptions { Enabled = true, NodeId = nodeId, SharedSecret = "secret" }),
        NullLogger<ClusterReplicationHealerRunner>.Instance);

    private ClusterPendingDeletionRunner CreatePendingDeletionRunner(string nodeId) => new(
        BuildScopeFactory(nodeId),
        new ClusterLeaseService(BuildScopeFactory(nodeId), Options.Create(new ClusterOptions { NodeId = nodeId })),
        Options.Create(new ClusterOptions { Enabled = true, NodeId = nodeId, SharedSecret = "secret" }),
        NullLogger<ClusterPendingDeletionRunner>.Instance);

    private IServiceScopeFactory BuildScopeFactory(string nodeId)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => CreateDb());
        services.AddSingleton<IObjectStorage>(_ => network.GetStorage(nodeId));
        services.AddSingleton<IClusterPeerClient>(network);
        services.AddSingleton(Options.Create(new ClusterOptions { Enabled = true, NodeId = nodeId, SharedSecret = "secret" }));
        services.AddLogging();
        services.AddScoped<IClusterBlobRouter, ClusterBlobRouter>();
        return services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
    }

    private async Task SeedThreeNodeClusterAsync(int desiredReplicas, int minQuorum)
    {
        await SeedNodesAsync([("node-1", "rack-a"), ("node-2", "rack-b"), ("node-3", "rack-c")]);
        await SeedPolicyAsync(desiredReplicas, minQuorum);
    }

    private async Task SeedNodesAsync(IReadOnlyList<(string NodeId, string Domain)> nodes)
    {
        await using var db = CreateDb();
        foreach (var (nodeId, domain) in nodes)
        {
            var endpoint = $"http://{nodeId}.local:8080";
            network.RegisterNode(nodeId, endpoint);
            db.ClusterNodes.Add(new ClusterNode
            {
                Id = Guid.NewGuid(),
                NodeId = nodeId,
                InstanceId = Guid.NewGuid(),
                AdvertiseEndpoint = endpoint,
                FailureDomain = domain,
                Status = ClusterNodeStatus.Healthy,
                CapacityBytes = 100L * 1024 * 1024 * 1024,
                FreeBytes = 80L * 1024 * 1024 * 1024,
                LastHeartbeatUtc = DateTime.UtcNow
            });
        }
        await db.SaveChangesAsync();
    }

    private async Task SeedPolicyAsync(int desiredReplicas, int minQuorum)
    {
        await using var db = CreateDb();
        var existing = await db.ClusterSettings.SingleOrDefaultAsync(x => x.Id == ClusterSetting.SingletonId);
        if (existing is null)
        {
            db.ClusterSettings.Add(new ClusterSetting
            {
                Id = ClusterSetting.SingletonId,
                DesiredReplicationFactor = desiredReplicas,
                MinWriteQuorum = minQuorum,
                BackfillMaxBytesPerSecond = 0,
                BackfillMaxConcurrency = 2
            });
        }
        else
        {
            existing.DesiredReplicationFactor = desiredReplicas;
            existing.MinWriteQuorum = minQuorum;
            existing.BackfillMaxBytesPerSecond = 0;
        }
        await db.SaveChangesAsync();
    }

    private async Task SeedBucketAsync(string name)
    {
        await using var db = CreateDb();
        db.Buckets.Add(new Bucket { Id = Guid.NewGuid(), Name = name });
        await db.SaveChangesAsync();
    }

    private async Task SetNodeStatusInDbAsync(string nodeId, ClusterNodeStatus status)
    {
        await using var db = CreateDb();
        await db.ClusterNodes.Where(x => x.NodeId == nodeId)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, status));
    }

    private async Task<ApiKeyService> SeedApiKeyAsync(string accessKey, string secretKey)
    {
        var dp = new EphemeralDataProtectionProvider();
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["S3:DefaultAccessKey"] = accessKey,
            ["S3:DefaultSecretKey"] = secretKey
        }).Build();

        await using var db = CreateDb();
        var audit = new AuditLogWriter(db, new HttpContextAccessor(), NullLogger<AuditLogWriter>.Instance);
        var svc = new ApiKeyService(db, dp, cfg, audit, NullLogger<ApiKeyService>.Instance);
        await svc.SyncSystemDefaultKeyAsync(CancellationToken.None);
        return new ApiKeyService(CreateDb(), dp, cfg, new AuditLogWriter(CreateDb(), new HttpContextAccessor(), NullLogger<AuditLogWriter>.Instance), NullLogger<ApiKeyService>.Instance);
    }

    private S3ProtocolController CreateS3Controller(
        StorageDbContext db,
        string nodeId,
        ApiKeyService apiKeyService,
        string accessKey,
        string secretKey,
        string method,
        string path,
        string queryString,
        byte[]? body = null)
    {
        var router = CreateRouter(db, nodeId);
        var storageSvc = CreateStorageService(db, nodeId);
        var audit = new AuditLogWriter(db, new HttpContextAccessor(), NullLogger<AuditLogWriter>.Instance);
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["S3:DefaultAccessKey"] = accessKey,
            ["S3:DefaultSecretKey"] = secretKey
        }).Build();

        var services = new ServiceCollection()
            .AddSingleton(db)
            .AddSingleton<IStorageService>(storageSvc)
            .AddSingleton<IClusterBlobRouter>(router)
            .AddSingleton<IAuditLogWriter>(audit)
            .AddSingleton<IApiKeyService>(apiKeyService)
            .BuildServiceProvider();

        var httpContext = new DefaultHttpContext { RequestServices = services };
        httpContext.Request.Method = method;
        httpContext.Request.Scheme = "http";
        httpContext.Request.Host = new HostString("cluster.local");
        httpContext.Request.Path = path;
        httpContext.Request.QueryString = new QueryString(queryString);
        var bytes = body ?? [];
        httpContext.Request.Body = new MemoryStream(bytes);
        httpContext.Request.ContentLength = bytes.Length;
        httpContext.Request.ContentType = "application/octet-stream";

        SignSigV4(httpContext.Request, accessKey, secretKey, bytes);

        return new S3ProtocolController(network.GetStorage(nodeId), cfg, router)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };
    }

    private static void SignSigV4(HttpRequest request, string accessKey, string secretKey, byte[] body)
    {
        var now = DateTime.UtcNow;
        var amzDate = now.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var dateStamp = now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var payloadHash = Convert.ToHexString(SHA256.HashData(body)).ToLowerInvariant();
        request.Headers["Host"] = request.Host.Value;
        request.Headers["x-amz-date"] = amzDate;
        request.Headers["x-amz-content-sha256"] = payloadHash;

        var canonicalQuery = string.Join("&", request.Query
            .SelectMany(kv => kv.Value.Select(v => (Key: Uri.EscapeDataString(kv.Key), Val: Uri.EscapeDataString(v ?? ""))))
            .OrderBy(x => x.Key, StringComparer.Ordinal).ThenBy(x => x.Val, StringComparer.Ordinal)
            .Select(x => $"{x.Key}={x.Val}"));
        var canonicalHeaders = $"host:{request.Host.Value}\nx-amz-content-sha256:{payloadHash}\nx-amz-date:{amzDate}\n";
        const string signedHeaders = "host;x-amz-content-sha256;x-amz-date";
        var canonicalRequest = $"{request.Method}\n{request.Path.Value}\n{canonicalQuery}\n{canonicalHeaders}\n{signedHeaders}\n{payloadHash}";
        var scope = $"{dateStamp}/us-east-1/s3/aws4_request";
        var stringToSign = $"AWS4-HMAC-SHA256\n{amzDate}\n{scope}\n{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRequest))).ToLowerInvariant()}";

        var kDate = HMACSHA256.HashData(Encoding.UTF8.GetBytes("AWS4" + secretKey), Encoding.UTF8.GetBytes(dateStamp));
        var kRegion = HMACSHA256.HashData(kDate, Encoding.UTF8.GetBytes("us-east-1"));
        var kService = HMACSHA256.HashData(kRegion, Encoding.UTF8.GetBytes("s3"));
        var kSigning = HMACSHA256.HashData(kService, Encoding.UTF8.GetBytes("aws4_request"));
        var sig = Convert.ToHexString(HMACSHA256.HashData(kSigning, Encoding.UTF8.GetBytes(stringToSign))).ToLowerInvariant();
        request.Headers.Authorization = $"AWS4-HMAC-SHA256 Credential={accessKey}/{scope}, SignedHeaders={signedHeaders}, Signature={sig}";
    }

    private static DiskSpaceGuard CreateDiskGuard() => new(
        new FakeVolumeReader(),
        Options.Create(new DiskSpaceOptions()));

    private sealed class FakeVolumeReader : IStorageVolumeReader
    {
        public StorageVolumeCapacity Read() => new("/app/data", 100L * 1024 * 1024 * 1024, 80L * 1024 * 1024 * 1024);
    }

    private sealed class InMemoryClusterNetwork : IClusterPeerClient
    {
        private readonly Dictionary<string, MemoryObjectStorage> storageByNode = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> nodeByEndpoint = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> offlineNodes = new(StringComparer.Ordinal);

        public void RegisterNode(string nodeId, string endpoint)
        {
            if (!storageByNode.ContainsKey(nodeId))
                storageByNode[nodeId] = new MemoryObjectStorage();
            nodeByEndpoint[endpoint.TrimEnd('/')] = nodeId;
        }

        public MemoryObjectStorage GetStorage(string nodeId)
        {
            if (!storageByNode.TryGetValue(nodeId, out var s))
            {
                s = new MemoryObjectStorage();
                storageByNode[nodeId] = s;
            }
            return s;
        }

        public void SetOffline(string nodeId, bool offline)
        {
            if (offline) offlineNodes.Add(nodeId);
            else offlineNodes.Remove(nodeId);
        }

        private MemoryObjectStorage ResolveOnline(string endpoint)
        {
            var key = endpoint.TrimEnd('/');
            if (!nodeByEndpoint.TryGetValue(key, out var nodeId) || offlineNodes.Contains(nodeId))
                throw new HttpRequestException($"Simulated peer '{endpoint}' is unreachable.");
            return storageByNode[nodeId];
        }

        public async Task<StoredFile> PutRawBlobAsync(string endpoint, string path, Stream rawStream, string? expectedSha256, CancellationToken cancellationToken)
        {
            var storage = ResolveOnline(endpoint);
            var stored = await storage.WriteAsync(path, rawStream, cancellationToken);
            if (!string.IsNullOrWhiteSpace(expectedSha256)
                && !string.Equals(stored.ETag, expectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new StorageContentHashMismatchException();
            return stored;
        }

        public Task<Stream?> OpenContentReadAsync(string endpoint, string path, long? knownLength, CancellationToken cancellationToken) =>
            ResolveOnline(endpoint).OpenReadAsync(path, cancellationToken);

        public Task<Stream?> OpenRawReadAsync(string endpoint, string path, CancellationToken cancellationToken) =>
            ResolveOnline(endpoint).OpenReadAsync(path, cancellationToken);

        public Task<bool> ExistsAsync(string endpoint, string path, CancellationToken cancellationToken) =>
            ResolveOnline(endpoint).ExistsAsync(path, cancellationToken);

        public Task WriteMetadataAsync(string endpoint, string path, ObjectVersionStorageMetadata metadata, CancellationToken cancellationToken) =>
            ResolveOnline(endpoint).WriteMetadataAsync(path, metadata, cancellationToken);

        public async Task<PeerDeleteResponse?> DeleteBlobAsync(string endpoint, string path, bool deleteSidecar, CancellationToken cancellationToken)
        {
            var storage = ResolveOnline(endpoint);
            var existed = await storage.ExistsAsync(path, cancellationToken);
            if (deleteSidecar) await storage.DeleteAsync(path + ".mt", cancellationToken);
            await storage.DeleteAsync(path, cancellationToken);
            return new PeerDeleteResponse(existed);
        }

        public async Task<bool> PullBlobAsync(string targetEndpoint, PeerPullRequest request, CancellationToken cancellationToken)
        {
            var target = ResolveOnline(targetEndpoint);
            var source = ResolveOnline(request.SourceEndpoint);
            await using var stream = await source.OpenReadAsync(request.PhysicalPath, cancellationToken);
            if (stream is null) return false;
            var stored = await target.WriteAsync(request.PhysicalPath, stream, cancellationToken);
            if (!string.Equals(stored.ETag, request.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                return false;
            if (request.Metadata is not null)
                await target.WriteMetadataAsync(request.PhysicalPath, request.Metadata, cancellationToken);
            return true;
        }
    }
}
