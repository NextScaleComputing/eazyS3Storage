using System.Net;
using System.Threading.RateLimiting;
using EazyStorage.Infrastructure.Data;
using EazyStorage.Service.Areas.S3API;
using EazyStorage.Service.Core.Interfaces;
using EazyStorage.Service.Core.Services;
using EazyStorage.Service.Configuration;
using EazyStorage.Service.Documentation;
using EazyStorage.Service.HealthChecks;
using EazyStorage.Service.Authentication;
using EazyStorage.Service.Cluster;
using EazyStorage.Service.Infrastructure.Repositories;
using EazyStorage.Service.Operations;
using EazyStorage.Service.Storage;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = null);
var adminKey = AdminCredentialValidator.GetConfiguredKey(builder.Configuration);
if (string.IsNullOrWhiteSpace(adminKey) || adminKey.Length > 2048)
    throw new InvalidOperationException(AdminCredentialValidator.Message("RequiredKey"));
DatabaseStartupSafety.Validate(builder.Environment, builder.Configuration);
var databaseProvider = ConfigReader.GetDatabaseProvider(builder.Configuration);
var connectionString = ConfigReader.GetConnectionString(builder.Configuration, databaseProvider);
var otlpEndpoint = Uri.TryCreate(builder.Configuration["OpenTelemetry:Otlp:Endpoint"], UriKind.Absolute, out var configuredOtlpEndpoint)
    ? configuredOtlpEndpoint
    : null;

builder.Logging.AddOpenTelemetry(options =>
{
    options.IncludeFormattedMessage = true;
    options.IncludeScopes = true;
    options.ParseStateValues = true;
    if (otlpEndpoint is not null)
        options.AddOtlpExporter(exporterOptions => exporterOptions.Endpoint = otlpEndpoint);
});

var telemetry = builder.Services.AddOpenTelemetry()
    .ConfigureResource(resource => resource.AddService("EazyStorage"))
    .WithTracing(tracing =>
    {
        tracing
            .AddAspNetCoreInstrumentation()
            .AddHttpClientInstrumentation()
            .AddSource(OperationalTelemetry.ActivitySourceName);
        if (otlpEndpoint is not null)
            tracing.AddOtlpExporter(exporterOptions => exporterOptions.Endpoint = otlpEndpoint);
    })
    .WithMetrics(metrics =>
    {
        metrics
            .AddAspNetCoreInstrumentation()
            .AddHttpClientInstrumentation()
            .AddRuntimeInstrumentation()
            .AddMeter(OperationalTelemetry.MeterName);
        if (otlpEndpoint is not null)
            metrics.AddOtlpExporter(exporterOptions => exporterOptions.Endpoint = otlpEndpoint);
    });

if (databaseProvider == DatabaseProvider.PostgreSql)
{
    builder.Services.AddDbContext<PostgresStorageDbContext>(options =>
        options
            .UseLazyLoadingProxies()
            .UseNpgsql(connectionString, npgsqlOptions => npgsqlOptions.EnableRetryOnFailure()));
    builder.Services.AddScoped<StorageDbContext>(sp => sp.GetRequiredService<PostgresStorageDbContext>());
}
else
{
    builder.Services.AddDbContext<StorageDbContext>(options =>
        options
            .UseLazyLoadingProxies()
            .UseMySql(
                connectionString,
                ServerVersion.AutoDetect(connectionString),
                mySqlOptions => mySqlOptions.EnableRetryOnFailure()));
}

var dataProtectionKeysPath = GetDataProtectionKeysPath(builder.Environment);
Directory.CreateDirectory(dataProtectionKeysPath);
builder.Services.AddSingleton<DatabaseXmlRepository>();
builder.Services.AddDataProtection()
    .SetApplicationName("EazyStorage");
builder.Services.AddOptions<KeyManagementOptions>()
    .Configure<DatabaseXmlRepository>((opts, repo) => opts.XmlRepository = repo);

builder.Services.AddOptions<ClusterOptions>()
    .Bind(builder.Configuration.GetSection(ClusterOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();
var clusterOptions = builder.Configuration.GetSection(ClusterOptions.SectionName).Get<ClusterOptions>() ?? new ClusterOptions();
if (clusterOptions.Enabled && builder.Environment.IsProduction() && string.IsNullOrWhiteSpace(clusterOptions.SharedSecret))
    throw new InvalidOperationException("Cluster:SharedSecret is required in Production when Cluster:Enabled is true.");

builder.Services.AddSingleton<NodeIdentityStore>();
builder.Services.AddHttpClient(HttpClusterPeerClient.HttpClientName, client =>
{
    client.Timeout = TimeSpan.FromSeconds(Math.Clamp(clusterOptions.PeerRequestTimeoutSeconds, 5, 600));
    client.DefaultRequestVersion = HttpVersion.Version20;
    client.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
}).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
{
    PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    SslOptions = clusterOptions.AllowSelfSignedPeerTls
        ? new System.Net.Security.SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, _, _, _) => true }
        : new System.Net.Security.SslClientAuthenticationOptions()
});
builder.Services.AddSingleton<IClusterPeerClient, HttpClusterPeerClient>();
builder.Services.AddSingleton<IClusterLeaseService, ClusterLeaseService>();
builder.Services.AddSingleton<ClusterMembershipService>();
builder.Services.AddHostedService<ClusterHeartbeatService>();
builder.Services.AddScoped<IClusterBlobRouter, ClusterBlobRouter>();
builder.Services.AddSingleton<ClusterReplicationHealerRunner>();
builder.Services.AddHostedService<ClusterReplicationHealerBackgroundService>();
builder.Services.AddSingleton<ClusterPendingDeletionRunner>();
builder.Services.AddHostedService<ClusterPendingDeletionBackgroundService>();
builder.Services.AddScoped<ClusterManagementService>();
builder.Services.AddOptions<BlobEncryptionOptions>()
    .Bind(builder.Configuration.GetSection(BlobEncryptionOptions.SectionName));
builder.Services.AddSingleton<IBlobEncryptionService, BlobEncryptionService>();
builder.Services.AddScoped<IObjectStorage, LocalObjectStorage>();
builder.Services.AddSingleton<StorageMutationLock>();
builder.Services.AddOptions<DiskSpaceOptions>()
    .Bind(builder.Configuration.GetSection(DiskSpaceOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddSingleton<IStorageVolumeReader, StorageVolumeReader>();
builder.Services.AddSingleton<DiskSpaceGuard>();
builder.Services.AddHostedService<DiskSpaceMonitor>();
builder.Services.AddOptions<RecycleBinOptions>()
    .Bind(builder.Configuration.GetSection(RecycleBinOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddHostedService<ObjectVersionMetadataReconciliationService>();
builder.Services.AddOptions<VersionRetentionOptions>()
    .Bind(builder.Configuration.GetSection(VersionRetentionOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddOptions<IntegrityScrubOptions>()
    .Bind(builder.Configuration.GetSection(IntegrityScrubOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddOptions<AlertingOptions>()
    .Bind(builder.Configuration.GetSection(AlertingOptions.SectionName));
builder.Services.AddOptions<ProxyOptions>()
    .Bind(builder.Configuration.GetSection(ProxyOptions.SectionName));
builder.Services.AddOptions<RateLimitingOptions>()
    .Bind(builder.Configuration.GetSection(RateLimitingOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddHttpClient("AlertWebhooks");
builder.Services.AddSingleton<IAlertWebhookService, AlertWebhookService>();
builder.Services.AddSingleton<StorageCleanupRunner>();
builder.Services.AddHostedService<RecycleBinCleanupService>();
builder.Services.AddSingleton<IntegrityScrubberRunner>();
builder.Services.AddHostedService<IntegrityScrubBackgroundService>();
builder.Services.AddScoped<PrometheusMetricsExporter>();
builder.Services.AddScoped<DisasterRecoveryService>();
builder.Services.AddScoped<SystemMonitoringService>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped(services =>
{
    var context = services.GetRequiredService<IHttpContextAccessor>().HttpContext;
    return new EazyStorage.Service.Core.Models.StorageOperationContext
    {
        Actor = context?.User.Identity?.Name ?? "system",
        IsAdministrator = context?.User.IsInRole("Admin") == true,
        CorrelationId = System.Diagnostics.Activity.Current?.TraceId.ToString() ?? context?.TraceIdentifier,
        ClientIpAddress = context?.Connection.RemoteIpAddress?.ToString()
    };
});
builder.Services.AddScoped<IAuditLogWriter, AuditLogWriter>();
builder.Services.AddScoped<IUserService, UserService>();
builder.Services.AddScoped<IApiKeyService, ApiKeyService>();
builder.Services.AddHostedService<ApiKeyAuditCleanupService>();
builder.Services.AddMemoryCache();
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
    options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat([
        "application/xml",
        "text/xml",
        "image/svg+xml"
    ]);
});
builder.Services.AddScoped<IStorageService, StorageService>();
var mvcBuilder = builder.Services.AddControllersWithViews();
if (builder.Environment.IsDevelopment())
    mvcBuilder.AddRazorRuntimeCompilation();
builder.Services.AddProblemDetails();
var swaggerEnabled = builder.Configuration.GetValue("Swagger:Enabled", true);
if (swaggerEnabled) builder.Services.AddManagementSwagger();
builder.Services.AddHealthChecks()
    .AddCheck<MariaDbHealthCheck>(databaseProvider == DatabaseProvider.PostgreSql ? "postgresql" : "mariadb", tags: ["ready"])
    .AddCheck<LocalStorageHealthCheck>("local-storage", tags: ["ready"])
    .AddCheck("self", () => HealthCheckResult.Healthy(), tags: ["live"]);
var proxyOptions = builder.Configuration.GetSection(ProxyOptions.SectionName).Get<ProxyOptions>() ?? new ProxyOptions();
var rateLimitOptions = builder.Configuration.GetSection(RateLimitingOptions.SectionName).Get<RateLimitingOptions>() ?? new RateLimitingOptions();

if (proxyOptions.TrustForwardedHeaders)
{
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
        if (proxyOptions.KnownProxies.Length > 0)
        {
            foreach (var proxyIp in proxyOptions.KnownProxies)
            {
                if (IPAddress.TryParse(proxyIp, out var ip))
                    options.KnownProxies.Add(ip);
            }
        }
        else
        {
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
        }
    });
}

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy(RateLimitPolicies.Login, httpContext =>
        rateLimitOptions.Enabled
            ? RateLimitPartition.GetFixedWindowLimiter(
                httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = rateLimitOptions.LoginPermitLimit, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 })
            : RateLimitPartition.GetNoLimiter("disabled"));
    options.AddPolicy(RateLimitPolicies.AdminApi, httpContext =>
        rateLimitOptions.Enabled
            ? RateLimitPartition.GetFixedWindowLimiter(
                httpContext.User.Identity?.Name ?? httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = rateLimitOptions.AdminApiPermitLimit, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 })
            : RateLimitPartition.GetNoLimiter("disabled"));
    options.AddPolicy(RateLimitPolicies.S3, httpContext =>
    {
        if (!rateLimitOptions.Enabled) return RateLimitPartition.GetNoLimiter("disabled");
        var partitionKey = AwsSignatureV4.TryGetAccessKey(httpContext.Request, out var accessKey, out _)
            ? $"key:{accessKey}"
            : $"ip:{httpContext.Connection.RemoteIpAddress}";
        return RateLimitPartition.GetFixedWindowLimiter(
            partitionKey,
            _ => new FixedWindowRateLimiterOptions { PermitLimit = rateLimitOptions.S3PermitLimit, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
    });
});

builder.Services.AddScoped<AdminCookieEvents>();
builder.Services
    .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "EazyStorage.Auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = proxyOptions.CookieSecurePolicy;
        options.LoginPath = "/login";
        options.AccessDeniedPath = "/access-denied";
        options.EventsType = typeof(AdminCookieEvents);
    });
builder.Services.AddAdminApiAuthentication();

builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
});

var app = builder.Build();

if (databaseProvider == DatabaseProvider.PostgreSql)
{
    var pgConnection = new Npgsql.NpgsqlConnectionStringBuilder(connectionString);
    app.Logger.LogInformation(
        "PostgreSQL connection target: Host={Host}; Port={Port}; Database={Database}; User={User}; Password=[REDACTED]",
        pgConnection.Host,
        pgConnection.Port,
        pgConnection.Database,
        pgConnection.Username);
}
else
{
    var databaseConnection = new MySqlConnector.MySqlConnectionStringBuilder(connectionString);
    app.Logger.LogInformation(
        "MariaDB connection target: Server={Server}; Port={Port}; Database={Database}; User={User}; Password=[REDACTED]",
        databaseConnection.Server,
        databaseConnection.Port,
        databaseConnection.Database,
        databaseConnection.UserID);
}

if (app.Environment.IsProduction())
{
    if (AdminCredentialValidator.IsUsingDefaultAdminPassword(builder.Configuration))
        app.Logger.LogWarning("SECURITY WARNING: Default fallback password is active for the environment-managed admin user in Production. Set Admin__Password immediately.");
    if (AdminCredentialValidator.IsUsingDefaultS3Key(builder.Configuration))
        app.Logger.LogWarning("SECURITY WARNING: Default fallback credential is active for the environment-managed S3 API key in Production. Set S3__DefaultAccessKey/S3__DefaultSecretKey or APIKey immediately.");
}

var autoMigrate = builder.Configuration.GetValue("Database:AutoMigrate", true);
if (!app.Environment.IsProduction() && builder.Configuration.GetValue<bool>("Database:ResetOnStartup"))
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
    await DatabaseSeeder.EnsureDatabaseDeletedAsync(db);
    await DatabaseSeeder.MigrateDbContextAsync(db);
    await DatabaseSeeder.CreateSampleDataAsync(db);
}
else if (autoMigrate)
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
    await DatabaseSeeder.MigrateDbContextAsync(db);
}

if (databaseProvider == DatabaseProvider.PostgreSql)
{
    var migrationOptions = ConfigReader.GetMariaDbMigrationOptions(builder.Configuration);
    await using var scope = app.Services.CreateAsyncScope();
    var pgDb = scope.ServiceProvider.GetRequiredService<PostgresStorageDbContext>();
    await MariaDbToPostgresCopyService.RunIfNeededAsync(pgDb, migrationOptions, app.Logger);
}

await ImportLegacyDataProtectionKeysAsync(app.Services, dataProtectionKeysPath, app.Logger);
await app.Services.GetRequiredService<ClusterMembershipService>().RegisterAndValidateLocalNodeAsync(CancellationToken.None);
await SyncEnvironmentCredentialsAsync(app.Services);
await RunStartupReconcilersAsync(app.Services, clusterOptions.Enabled);

if (proxyOptions.TrustForwardedHeaders)
    app.UseForwardedHeaders();
app.UseExceptionHandler();
app.UseMiddleware<OperationalContextMiddleware>();
if (swaggerEnabled) app.UseManagementSwagger();
app.UseResponseCompression();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        ctx.Context.Response.Headers.CacheControl = "public,max-age=604800";
    }
});
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.UseMiddleware<ApiKeyAuditMiddleware>();
app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("live")
}).AllowAnonymous();
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready")
}).AllowAnonymous();
app.MapGet("/metrics", async (HttpContext context, PrometheusMetricsExporter exporter, IConfiguration config) =>
{
    var scrapeToken = config["Metrics:ScrapeToken"];
    var authorized = false;
    if (!string.IsNullOrWhiteSpace(scrapeToken))
    {
        var authHeader = context.Request.Headers.Authorization.FirstOrDefault();
        if (authHeader is not null && authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            && AdminCredentialValidator.FixedTimeEquals(authHeader["Bearer ".Length..].Trim(), scrapeToken.Trim()))
            authorized = true;
    }

    if (!authorized)
    {
        var authResult = await context.AuthenticateAsync(AdminApiAuthentication.Scheme);
        authorized = authResult.Succeeded && authResult.Principal?.IsInRole(RoleNames.Admin) == true;
    }

    if (!authorized) return Results.Unauthorized();
    var body = await exporter.RenderAsync(context.RequestAborted);
    return Results.Text(body, "text/plain; version=0.0.4; charset=utf-8");
}).AllowAnonymous();
app.MapControllers();
app.MapControllerRoute(
    name: "areas",
    pattern: "{area:exists}/{controller=Home}/{action=Index}/{id?}");
app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");
app.Run();

static async Task ImportLegacyDataProtectionKeysAsync(IServiceProvider services, string legacyDir, ILogger logger)
{
    await using var scope = services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
    await DataProtectionKeyMigrator.ImportLegacyFileKeysAsync(db, legacyDir, logger, CancellationToken.None);
}

static async Task RunStartupReconcilersAsync(IServiceProvider services, bool clusterEnabled)
{
    var leaseService = clusterEnabled ? services.GetService<IClusterLeaseService>() : null;
    var lease = leaseService is not null
        ? await leaseService.TryAcquireAsync("startup-reconcile", TimeSpan.FromMinutes(5), CancellationToken.None)
        : null;
    if (clusterEnabled && leaseService is not null && lease is null)
        return;

    try
    {
        await ReconcileMissingHashesAsync(services);
        await ReconcileMissingObjectFoldersAsync(services);
        await ReconcileBucketUsageAsync(services);
    }
    finally
    {
        if (leaseService is not null && lease is not null)
            await leaseService.ReleaseAsync(lease, CancellationToken.None);
    }
}

static async Task SyncEnvironmentCredentialsAsync(IServiceProvider services)
{
    await using var scope = services.CreateAsyncScope();
    var users = scope.ServiceProvider.GetRequiredService<IUserService>();
    await users.SyncSystemAdminAsync(CancellationToken.None);
    var apiKeys = scope.ServiceProvider.GetRequiredService<IApiKeyService>();
    await apiKeys.SyncSystemDefaultKeyAsync(CancellationToken.None);
}

static async Task ReconcileMissingHashesAsync(IServiceProvider services)
{
    await using var scope = services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
    await ObjectHashReconciler.ReconcileMissingHashesAsync(db);
}

static async Task ReconcileMissingObjectFoldersAsync(IServiceProvider services)
{
    await using var scope = services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
    await ObjectFolderResolver.ReconcileMissingObjectFoldersAsync(db);
}

static async Task ReconcileBucketUsageAsync(IServiceProvider services)
{
    await using var scope = services.CreateAsyncScope();
    var storage = scope.ServiceProvider.GetRequiredService<IStorageService>();
    await storage.ReconcileBucketUsageAsync(CancellationToken.None);
}

static string GetStorageRootPath(IWebHostEnvironment environment) =>
    Path.Combine(environment.ContentRootPath, "data");

static string GetDataProtectionKeysPath(IWebHostEnvironment environment) =>
    Path.Combine(GetStorageRootPath(environment), "DataProtection-Keys");
