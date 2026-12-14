using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using EazyStorage.Infrastructure.Data;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Areas.AdminAPI.Models;
using EazyStorage.Service.Areas.S3API;
using EazyStorage.Service.Authentication;
using EazyStorage.Service.Core.Interfaces;
using EazyStorage.Service.Core.Services;
using EazyStorage.Service.Operations;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace EazyStorage.Tests;

public sealed class EnterpriseAuthAndApiKeyTests : IAsyncLifetime
{
    private readonly SqliteConnection connection = new("DataSource=:memory:");
    private readonly MemoryObjectStorage objectStorage = new();
    private readonly StorageMutationLock mutationLock = new();
    private readonly IDataProtectionProvider dataProtection = new EphemeralDataProtectionProvider();
    private StorageDbContext db = null!;
    private StorageService storage = null!;
    private AuditLogWriter audit = null!;

    public async Task InitializeAsync()
    {
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<StorageDbContext>()
            .UseSqlite(connection)
            .Options;
        db = new StorageDbContext(options);
        await db.Database.EnsureCreatedAsync();
        storage = new StorageService(db, objectStorage, mutationLock);
        audit = new AuditLogWriter(db, new HttpContextAccessor(), NullLogger<AuditLogWriter>.Instance);
    }

    public async Task DisposeAsync()
    {
        await db.DisposeAsync();
        await connection.DisposeAsync();
        mutationLock.Dispose();
    }

    [Fact]
    public async Task StartupSyncAlwaysUpsertsEnvAdminAndProtectsFromMutation()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Admin:Username"] = "rootadmin",
                ["Admin:Password"] = "InitialPass#123"
            })
            .Build();
        var userService = new UserService(db, config, audit, NullLogger<UserService>.Instance);

        var admin = await userService.SyncSystemAdminAsync(CancellationToken.None);
        Assert.Equal("rootadmin", admin.Username);
        Assert.Equal(UserRole.Admin, admin.Role);
        Assert.True(admin.IsEnabled);
        Assert.True(admin.IsSystemManaged);

        var initialStamp = admin.SecurityStamp;
        var authOk = await userService.AuthenticateAsync("rootadmin", "InitialPass#123", CancellationToken.None);
        Assert.True(authOk.Succeeded);

        // Re-syncing with the same password does not needlessly rotate SecurityStamp
        var sameSync = await userService.SyncSystemAdminAsync(CancellationToken.None);
        Assert.Equal(initialStamp, sameSync.SecurityStamp);

        // Protected from disable, demote, password reset, and delete
        var demote = await userService.UpdateAsync(admin.Id, new UpdateUserRequestData("X", UserRole.Viewer, true), "other", CancellationToken.None);
        Assert.False(demote.Succeeded);
        Assert.Equal(UserMutationErrorKind.Forbidden, demote.ErrorKind);

        var reset = await userService.ResetPasswordAsync(admin.Id, "Override#999", "other", CancellationToken.None);
        Assert.False(reset.Succeeded);
        Assert.Equal(UserMutationErrorKind.Forbidden, reset.ErrorKind);

        var delete = await userService.DeleteAsync(admin.Id, "other", CancellationToken.None);
        Assert.False(delete.Succeeded);
        Assert.Equal(UserMutationErrorKind.Forbidden, delete.ErrorKind);

        // Updating env password rotates SecurityStamp and unlocks any lockout
        for (var i = 0; i < UserService.MaxFailedLoginAttempts; i++)
            await userService.AuthenticateAsync("rootadmin", "wrong-pass", CancellationToken.None);
        var locked = await userService.AuthenticateAsync("rootadmin", "InitialPass#123", CancellationToken.None);
        Assert.False(locked.Succeeded);
        Assert.True(locked.IsLockedOut);

        config["Admin:Password"] = "RotatedPass#456";
        var synced = await userService.SyncSystemAdminAsync(CancellationToken.None);
        Assert.NotEqual(initialStamp, synced.SecurityStamp);
        Assert.Null(synced.LockoutEndUtc);
        Assert.Equal(0, synced.FailedLoginAttempts);

        Assert.False((await userService.AuthenticateAsync("rootadmin", "InitialPass#123", CancellationToken.None)).Succeeded);
        Assert.True((await userService.AuthenticateAsync("rootadmin", "RotatedPass#456", CancellationToken.None)).Succeeded);
    }

    [Fact]
    public async Task UserLifecycleSupportsRolesLockoutUnlockPasswordChangesAndSessionInvalidation()
    {
        var config = new ConfigurationBuilder().Build();
        var userService = new UserService(db, config, audit, NullLogger<UserService>.Instance);
        await userService.SyncSystemAdminAsync(CancellationToken.None);

        var created = await userService.CreateAsync(
            new CreateUserRequestData("operator1", "StrongPass#1", UserRole.Operator, "Ops One"),
            "admin",
            CancellationToken.None);
        Assert.True(created.Succeeded);
        var user = created.User!;
        var originalStamp = user.SecurityStamp;

        // Lockout after 5 failed attempts
        for (var i = 0; i < UserService.MaxFailedLoginAttempts; i++)
            Assert.False((await userService.AuthenticateAsync("operator1", "bad-password", CancellationToken.None)).Succeeded);

        var whileLocked = await userService.AuthenticateAsync("operator1", "StrongPass#1", CancellationToken.None);
        Assert.False(whileLocked.Succeeded);
        Assert.True(whileLocked.IsLockedOut);

        // Admin unlock restores access
        Assert.True((await userService.UnlockAsync(user.Id, "admin", CancellationToken.None)).Succeeded);
        Assert.True((await userService.AuthenticateAsync("operator1", "StrongPass#1", CancellationToken.None)).Succeeded);

        // Self-service password change rotates SecurityStamp
        var changed = await userService.ChangeOwnPasswordAsync(user.Id, "StrongPass#1", "NewStrongPass#2", CancellationToken.None);
        Assert.True(changed.Succeeded);
        Assert.NotEqual(originalStamp, changed.User!.SecurityStamp);
        Assert.False((await userService.AuthenticateAsync("operator1", "StrongPass#1", CancellationToken.None)).Succeeded);
        Assert.True((await userService.AuthenticateAsync("operator1", "NewStrongPass#2", CancellationToken.None)).Succeeded);

        // Disabling rotates SecurityStamp and blocks login
        var stampBeforeDisable = changed.User.SecurityStamp;
        var disabled = await userService.UpdateAsync(user.Id, new UpdateUserRequestData("Ops One", UserRole.Viewer, false), "admin", CancellationToken.None);
        Assert.True(disabled.Succeeded);
        Assert.NotEqual(stampBeforeDisable, disabled.User!.SecurityStamp);
        Assert.False((await userService.AuthenticateAsync("operator1", "NewStrongPass#2", CancellationToken.None)).Succeeded);

        // Delete succeeds for non-system user
        Assert.True((await userService.DeleteAsync(user.Id, "admin", CancellationToken.None)).Succeeded);
        Assert.Null(await userService.GetByIdAsync(user.Id, CancellationToken.None));
    }

    [Fact]
    public async Task DefaultEnvApiKeyHasAllBucketPermissionsAndRotatesCleanlyOnEnvChange()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["S3:DefaultAccessKey"] = "ENV_ACCESS_1",
                ["S3:DefaultSecretKey"] = "ENV_SECRET_1"
            })
            .Build();
        var apiKeyService = new ApiKeyService(db, dataProtection, config, audit, NullLogger<ApiKeyService>.Instance);

        var defaultKey = await apiKeyService.SyncSystemDefaultKeyAsync(CancellationToken.None);
        Assert.True(defaultKey.IsSystemManaged);
        Assert.True(defaultKey.AllBuckets);
        Assert.Equal(ApiKeyPermission.FullAccess, defaultKey.GlobalPermission);
        Assert.Equal("ENV_ACCESS_1", defaultKey.AccessKey);

        // Protected from mutation
        Assert.Equal(ApiKeyMutationErrorKind.Forbidden, (await apiKeyService.SuspendAsync(defaultKey.Id, "admin", CancellationToken.None)).ErrorKind);
        Assert.Equal(ApiKeyMutationErrorKind.Forbidden, (await apiKeyService.RevokeAsync(defaultKey.Id, "nope", "admin", CancellationToken.None)).ErrorKind);
        Assert.Equal(ApiKeyMutationErrorKind.Forbidden, (await apiKeyService.DeleteAsync(defaultKey.Id, "admin", CancellationToken.None)).ErrorKind);

        // S3 can upload and auto-create any bucket using the default env key
        using var services = BuildS3Services(config, apiKeyService);
        var put = SignedS3Controller(services, config, "ENV_ACCESS_1", "ENV_SECRET_1", "PUT", "/any-new-bucket/hello.txt", "hello");
        Assert.IsType<OkResult>(await put.PutObject("any-new-bucket", "hello.txt", CancellationToken.None));
        Assert.True(await db.Buckets.AnyAsync(x => x.Name == "any-new-bucket"));

        // Changing env access key revokes old system key and activates new one
        config["S3:DefaultAccessKey"] = "ENV_ACCESS_2";
        config["S3:DefaultSecretKey"] = "ENV_SECRET_2";
        var replacement = await apiKeyService.SyncSystemDefaultKeyAsync(CancellationToken.None);
        Assert.Equal("ENV_ACCESS_2", replacement.AccessKey);
        var oldKeyResolved = await apiKeyService.ResolveForS3Async("ENV_ACCESS_1", CancellationToken.None);
        Assert.Null(oldKeyResolved.ApiKey);
        Assert.Equal("AccessDenied", oldKeyResolved.ErrorCode);
    }

    [Fact]
    public async Task ApiKeyFullLifecycleRotationGraceWindowAndPerBucketScopingWorkEndToEnd()
    {
        var bucketA = new Bucket { Id = Guid.NewGuid(), Name = "bucket-a" };
        var bucketB = new Bucket { Id = Guid.NewGuid(), Name = "bucket-b" };
        var bucketC = new Bucket { Id = Guid.NewGuid(), Name = "bucket-c" };
        db.Buckets.AddRange(bucketA, bucketB, bucketC);
        await db.SaveChangesAsync();

        await storage.PutAsync("bucket-a", "file.txt", "text/plain", new MemoryStream("from-a"u8.ToArray()), CancellationToken.None);
        await storage.PutAsync("bucket-c", "secret.txt", "text/plain", new MemoryStream("from-c"u8.ToArray()), CancellationToken.None);

        var config = new ConfigurationBuilder().Build();
        var apiKeyService = new ApiKeyService(db, dataProtection, config, audit, NullLogger<ApiKeyService>.Instance);
        using var services = BuildS3Services(config, apiKeyService);

        // Create scoped key: ReadOnly on bucket-a, ReadWrite on bucket-b, NO access on bucket-c
        var created = await apiKeyService.CreateAsync(
            new CreateApiKeyInput(
                "worker-key",
                "Scoped worker",
                AllBuckets: false,
                GlobalPermission: ApiKeyPermission.ReadOnly,
                BucketGrants:
                [
                    new ApiKeyBucketGrantInput(bucketA.Id, ApiKeyPermission.ReadOnly),
                    new ApiKeyBucketGrantInput(bucketB.Id, ApiKeyPermission.ReadWrite)
                ],
                ExpiresUtc: DateTime.UtcNow.AddDays(30)),
            "admin",
            CancellationToken.None);
        Assert.True(created.Succeeded);
        var key = created.ApiKey!;
        var secret1 = created.PlaintextSecret!;

        // Secret is encrypted at rest (never plaintext)
        Assert.NotEqual(secret1, key.SecretCiphertext);

        // Allowed: Read bucket-a
        var readA = SignedS3Controller(services, config, key.AccessKey, secret1, "GET", "/bucket-a/file.txt");
        Assert.IsType<FileStreamResult>(await readA.GetObject("bucket-a", "file.txt", CancellationToken.None));

        // Denied: Write bucket-a (ReadOnly)
        var writeA = SignedS3Controller(services, config, key.AccessKey, secret1, "PUT", "/bucket-a/blocked.txt", "data");
        Assert.Equal(403, Assert.IsType<ContentResult>(await writeA.PutObject("bucket-a", "blocked.txt", CancellationToken.None)).StatusCode);

        // Denied: Read unassigned bucket-c
        var readC = SignedS3Controller(services, config, key.AccessKey, secret1, "GET", "/bucket-c/secret.txt");
        Assert.Equal(403, Assert.IsType<ContentResult>(await readC.GetObject("bucket-c", "secret.txt", CancellationToken.None)).StatusCode);

        // Denied: Create new bucket with scoped key
        var createBucket = SignedS3Controller(services, config, key.AccessKey, secret1, "PUT", "/unassigned-new");
        Assert.Equal(403, Assert.IsType<ContentResult>(await createBucket.CreateBucket("unassigned-new", CancellationToken.None)).StatusCode);

        // Allowed: Cross-bucket copy from bucket-a (ReadOnly) -> bucket-b (ReadWrite)
        var copyAtoB = SignedS3Controller(services, config, key.AccessKey, secret1, "PUT", "/bucket-b/copied.txt",
            headers: new() { ["x-amz-copy-source"] = "/bucket-a/file.txt" });
        Assert.Equal(200, Assert.IsType<ContentResult>(await copyAtoB.PutObject("bucket-b", "copied.txt", CancellationToken.None)).StatusCode);

        // Denied: Cross-bucket copy from unassigned bucket-c -> bucket-b
        var copyCtoB = SignedS3Controller(services, config, key.AccessKey, secret1, "PUT", "/bucket-b/stolen.txt",
            headers: new() { ["x-amz-copy-source"] = "/bucket-c/secret.txt" });
        Assert.Equal(403, Assert.IsType<ContentResult>(await copyCtoB.PutObject("bucket-b", "stolen.txt", CancellationToken.None)).StatusCode);

        // Suspend blocks access; Resume restores access
        Assert.True((await apiKeyService.SuspendAsync(key.Id, "admin", CancellationToken.None)).Succeeded);
        var whileSuspended = SignedS3Controller(services, config, key.AccessKey, secret1, "GET", "/bucket-a/file.txt");
        Assert.Equal(403, Assert.IsType<ContentResult>(await whileSuspended.GetObject("bucket-a", "file.txt", CancellationToken.None)).StatusCode);

        Assert.True((await apiKeyService.ResumeAsync(key.Id, "admin", CancellationToken.None)).Succeeded);
        var afterResume = SignedS3Controller(services, config, key.AccessKey, secret1, "GET", "/bucket-a/file.txt");
        Assert.IsType<FileStreamResult>(await afterResume.GetObject("bucket-a", "file.txt", CancellationToken.None));

        // Zero-downtime rotation with 24h grace window: BOTH secret1 and secret2 work
        var rotated = await apiKeyService.RotateSecretAsync(key.Id, graceHours: 24, "admin", CancellationToken.None);
        Assert.True(rotated.Succeeded);
        var secret2 = rotated.PlaintextSecret!;
        Assert.NotEqual(secret1, secret2);

        var usingOldDuringGrace = SignedS3Controller(services, config, key.AccessKey, secret1, "HEAD", "/bucket-a/file.txt");
        Assert.IsType<OkResult>(await usingOldDuringGrace.HeadObject("bucket-a", "file.txt", CancellationToken.None));

        var usingNewDuringGrace = SignedS3Controller(services, config, key.AccessKey, secret2, "HEAD", "/bucket-a/file.txt");
        Assert.IsType<OkResult>(await usingNewDuringGrace.HeadObject("bucket-a", "file.txt", CancellationToken.None));

        // Clearing previous secret ends grace window immediately
        Assert.True((await apiKeyService.ClearPreviousSecretAsync(key.Id, "admin", CancellationToken.None)).Succeeded);
        var oldAfterClear = SignedS3Controller(services, config, key.AccessKey, secret1, "HEAD", "/bucket-a/file.txt");
        Assert.Equal(403, Assert.IsType<ContentResult>(await oldAfterClear.HeadObject("bucket-a", "file.txt", CancellationToken.None)).StatusCode);
        var newAfterClear = SignedS3Controller(services, config, key.AccessKey, secret2, "HEAD", "/bucket-a/file.txt");
        Assert.IsType<OkResult>(await newAfterClear.HeadObject("bucket-a", "file.txt", CancellationToken.None));

        // Active key cannot be hard-deleted before revocation
        Assert.Equal(ApiKeyMutationErrorKind.Conflict, (await apiKeyService.DeleteAsync(key.Id, "admin", CancellationToken.None)).ErrorKind);

        // Revoke blocks S3 permanently, then hard delete succeeds
        Assert.True((await apiKeyService.RevokeAsync(key.Id, "Compromised", "admin", CancellationToken.None)).Succeeded);
        var afterRevoke = SignedS3Controller(services, config, key.AccessKey, secret2, "HEAD", "/bucket-a/file.txt");
        Assert.Equal(403, Assert.IsType<ContentResult>(await afterRevoke.HeadObject("bucket-a", "file.txt", CancellationToken.None)).StatusCode);

        Assert.True((await apiKeyService.DeleteAsync(key.Id, "admin", CancellationToken.None)).Succeeded);
        Assert.Null(await apiKeyService.GetByIdAsync(key.Id, CancellationToken.None));
    }

    [Fact]
    public async Task AdminApiAuthenticatesAdminUsersViaBasicAndRejectsNonAdminsAndS3Keys()
    {
        await using var apiConnection = new SqliteConnection("DataSource=:memory:");
        await apiConnection.OpenAsync();

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [] });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Admin:Username"] = "admin",
            ["Admin:Password"] = "EnvAdmin#123",
            ["APIKey"] = "EnvBearerKey#123"
        });
        builder.Services.AddDbContext<StorageDbContext>(options => options.UseSqlite(apiConnection));
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddSingleton<IObjectStorage, MemoryObjectStorage>();
        builder.Services.AddSingleton<StorageMutationLock>();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<IAuditLogWriter, AuditLogWriter>();
        builder.Services.AddScoped<IUserService, UserService>();
        builder.Services.AddScoped<IApiKeyService, ApiKeyService>();
        builder.Services.AddControllers().AddApplicationPart(typeof(Service.Areas.AdminAPI.Controllers.UsersController).Assembly);
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie();
        builder.Services.AddAdminApiAuthentication();

        await using var app = builder.Build();
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var scopedDb = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
            await scopedDb.Database.EnsureCreatedAsync();
            await scope.ServiceProvider.GetRequiredService<IUserService>().SyncSystemAdminAsync(CancellationToken.None);
            await scope.ServiceProvider.GetRequiredService<IApiKeyService>().SyncSystemDefaultKeyAsync(CancellationToken.None);
        }

        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();

        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(address) };

        // Create an Operator and a second Admin using Bearer env APIKey
        using (var createAdminReq = new HttpRequestMessage(HttpMethod.Post, "/api/users")
        {
            Content = JsonContent.Create(new { username = "alice", password = "AlicePassword#1", role = "Admin" })
        })
        {
            createAdminReq.Headers.TryAddWithoutValidation("Authorization", "Bearer EnvBearerKey#123");
            using var res = await client.SendAsync(createAdminReq);
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        }

        using (var createOpReq = new HttpRequestMessage(HttpMethod.Post, "/api/users")
        {
            Content = JsonContent.Create(new { username = "bobops", password = "BobPassword#1", role = "Operator" })
        })
        {
            createOpReq.Headers.TryAddWithoutValidation("Authorization", Basic("alice", "AlicePassword#1"));
            using var res = await client.SendAsync(createOpReq);
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        }

        // Operator cannot call Admin API
        using (var opReq = new HttpRequestMessage(HttpMethod.Get, "/api/users"))
        {
            opReq.Headers.TryAddWithoutValidation("Authorization", Basic("bobops", "BobPassword#1"));
            using var res = await client.SendAsync(opReq);
            Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        }

        // Admin user creates a DB API key via /api/apikeys, rotates, revokes, and deletes it
        ApiKeySecretApiResponse createdKey;
        using (var createKeyReq = new HttpRequestMessage(HttpMethod.Post, "/api/apikeys")
        {
            Content = JsonContent.Create(new { name = "api-test-key", allBuckets = true, globalPermission = "ReadOnly" })
        })
        {
            createKeyReq.Headers.TryAddWithoutValidation("Authorization", Basic("alice", "AlicePassword#1"));
            using var res = await client.SendAsync(createKeyReq);
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
            createdKey = (await res.Content.ReadFromJsonAsync<ApiKeySecretApiResponse>())!;
            Assert.False(string.IsNullOrWhiteSpace(createdKey.SecretKey));
        }

        // S3-only DB API key cannot call /api/users via Bearer
        using (var s3BearerReq = new HttpRequestMessage(HttpMethod.Get, "/api/users"))
        {
            s3BearerReq.Headers.TryAddWithoutValidation("Authorization", $"Bearer {createdKey.SecretKey}");
            using var res = await client.SendAsync(s3BearerReq);
            Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        }

        // Rotate with grace period, revoke, then delete
        using (var rotateReq = new HttpRequestMessage(HttpMethod.Post, $"/api/apikeys/{createdKey.ApiKey.Id}/rotate")
        {
            Content = JsonContent.Create(new { graceHours = 12 })
        })
        {
            rotateReq.Headers.TryAddWithoutValidation("Authorization", Basic("alice", "AlicePassword#1"));
            using var res = await client.SendAsync(rotateReq);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            var rotated = await res.Content.ReadFromJsonAsync<ApiKeySecretApiResponse>();
            Assert.True(rotated!.ApiKey.HasActiveGraceSecret);
        }

        using (var revokeReq = new HttpRequestMessage(HttpMethod.Post, $"/api/apikeys/{createdKey.ApiKey.Id}/revoke")
        {
            Content = JsonContent.Create(new { reason = "Decommissioned" })
        })
        {
            revokeReq.Headers.TryAddWithoutValidation("Authorization", Basic("alice", "AlicePassword#1"));
            using var res = await client.SendAsync(revokeReq);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        using (var deleteReq = new HttpRequestMessage(HttpMethod.Delete, $"/api/apikeys/{createdKey.ApiKey.Id}"))
        {
            deleteReq.Headers.TryAddWithoutValidation("Authorization", Basic("alice", "AlicePassword#1"));
            using var res = await client.SendAsync(deleteReq);
            Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        }
    }

    [Fact]
    public async Task WebPortalEnforcesAdminOperatorAndViewerRbacBoundaries()
    {
        await using var webConn = new SqliteConnection("DataSource=:memory:");
        await webConn.OpenAsync();

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = [],
            ApplicationName = typeof(Service.Areas.Authen.Controllers.HomeController).Assembly.GetName().Name
        });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Admin:Username"] = "admin",
            ["Admin:Password"] = "AdminPass#123"
        });
        builder.Services.AddDbContext<StorageDbContext>(options => options.UseSqlite(webConn));
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddSingleton<IObjectStorage, MemoryObjectStorage>();
        builder.Services.AddSingleton<StorageMutationLock>();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<IAuditLogWriter, AuditLogWriter>();
        builder.Services.AddScoped<IUserService, UserService>();
        builder.Services.AddScoped<IApiKeyService, ApiKeyService>();
        builder.Services.AddScoped<IStorageService, StorageService>();
        builder.Services.AddScoped<AdminCookieEvents>();
        builder.Services.AddControllersWithViews();
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
        {
            options.LoginPath = "/login";
            options.AccessDeniedPath = "/access-denied";
            options.EventsType = typeof(AdminCookieEvents);
        });
        builder.Services.AddAdminApiAuthentication();

        await using var app = builder.Build();
        var bucketId = Guid.NewGuid();
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var scopedDb = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
            await scopedDb.Database.EnsureCreatedAsync();
            scopedDb.Buckets.Add(new Bucket { Id = bucketId, Name = "rbac-bucket" });
            await scopedDb.SaveChangesAsync();

            var users = scope.ServiceProvider.GetRequiredService<IUserService>();
            await users.SyncSystemAdminAsync(CancellationToken.None);
            await users.CreateAsync(new CreateUserRequestData("ops", "OpsPass#123", UserRole.Operator), "admin", CancellationToken.None);
            await users.CreateAsync(new CreateUserRequestData("view", "ViewPass#123", UserRole.Viewer), "admin", CancellationToken.None);
        }

        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        app.MapControllerRoute("areas", "{area:exists}/{controller=Home}/{action=Index}/{id?}");
        await app.StartAsync();

        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();

        async Task<HttpClient> SignInAsAsync(string username, string password)
        {
            var handler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false };
            var http = new HttpClient(handler) { BaseAddress = new Uri(address) };
            using var page = await http.GetAsync("/login");
            var html = await page.Content.ReadAsStringAsync();
            var token = System.Text.RegularExpressions.Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
            using var post = await http.PostAsync("/login", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["username"] = username,
                ["password"] = password,
                ["__RequestVerificationToken"] = WebUtility.HtmlDecode(token)
            }));
            Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);
            return http;
        }

        using var adminClient = await SignInAsAsync("admin", "AdminPass#123");
        using var opsClient = await SignInAsAsync("ops", "OpsPass#123");
        using var viewClient = await SignInAsAsync("view", "ViewPass#123");

        // Admin can access Users, ApiKeys, Audit, Recycle
        Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync("/Users")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync("/ApiKeys")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync("/Audit")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync($"/Buckets/{bucketId}/Recycle")).StatusCode);

        // Operator is blocked from Users, ApiKeys, Audit, Edit Bucket, but CAN access Recycle
        Assert.Equal("/access-denied", (await opsClient.GetAsync("/Users")).Headers.Location?.AbsolutePath);
        Assert.Equal("/access-denied", (await opsClient.GetAsync("/ApiKeys")).Headers.Location?.AbsolutePath);
        Assert.Equal("/access-denied", (await opsClient.GetAsync("/Audit")).Headers.Location?.AbsolutePath);
        Assert.Equal("/access-denied", (await opsClient.GetAsync($"/Buckets/{bucketId}/edit")).Headers.Location?.AbsolutePath);
        Assert.Equal(HttpStatusCode.OK, (await opsClient.GetAsync($"/Buckets/{bucketId}/Recycle")).StatusCode);

        // Viewer is blocked from Admin pages AND Recycle, but CAN view Buckets
        Assert.Equal("/access-denied", (await viewClient.GetAsync("/Users")).Headers.Location?.AbsolutePath);
        Assert.Equal("/access-denied", (await viewClient.GetAsync("/ApiKeys")).Headers.Location?.AbsolutePath);
        Assert.Equal("/access-denied", (await viewClient.GetAsync($"/Buckets/{bucketId}/Recycle")).Headers.Location?.AbsolutePath);
        Assert.Equal(HttpStatusCode.OK, (await viewClient.GetAsync("/Buckets")).StatusCode);
    }

    private ServiceProvider BuildS3Services(IConfiguration config, IApiKeyService apiKeyService)
    {
        var services = new ServiceCollection();
        services.AddSingleton(db);
        services.AddSingleton(config);
        services.AddSingleton(dataProtection);
        services.AddSingleton<IStorageService>(storage);
        services.AddSingleton<IAuditLogWriter>(audit);
        services.AddSingleton(apiKeyService);
        return services.BuildServiceProvider();
    }

    private S3ProtocolController SignedS3Controller(
        IServiceProvider services,
        IConfiguration config,
        string accessKey,
        string secretKey,
        string method,
        string path,
        string body = "",
        string query = "",
        Dictionary<string, string>? headers = null)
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

        var date = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var day = date[..8];
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body))).ToLowerInvariant();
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

        static byte[] H(byte[] k, string text) => HMACSHA256.HashData(k, Encoding.UTF8.GetBytes(text));
        var signingKey = H(H(H(H(Encoding.UTF8.GetBytes("AWS4" + secretKey), day), "us-east-1"), "s3"), "aws4_request");
        var sig = Convert.ToHexString(H(signingKey, toSign)).ToLowerInvariant();
        request.Headers.Authorization = $"AWS4-HMAC-SHA256 Credential={accessKey}/{scope}, SignedHeaders={signedNames}, Signature={sig}";
        return controller;
    }

    private static string Basic(string username, string password) =>
        "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"));
}
