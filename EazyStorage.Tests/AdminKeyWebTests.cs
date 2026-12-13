using System.Net;
using System.Security.Claims;
using System.Text.RegularExpressions;
using EazyStorage.Infrastructure.Data;
using EazyStorage.Service.Authentication;
using EazyStorage.Service.Operations;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace EazyStorage.Tests;

public sealed class AdminKeyWebTests : IAsyncLifetime
{
    private WebApplication app = null!;
    private HttpClient client = null!;
    private IConfiguration configuration = null!;
    private SqliteConnection connection = null!;
    private readonly RecordingAuditWriter audit = new();

    public async Task InitializeAsync()
    {
        connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = [],
            ApplicationName = typeof(Service.Areas.Authen.Controllers.HomeController).Assembly.GetName().Name
        });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Admin:Username"] = "admin",
            ["Admin:Password"] = "web-test-admin-key"
        });
        configuration = builder.Configuration;
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddDbContext<StorageDbContext>(options => options.UseSqlite(connection));
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddSingleton<IAuditLogWriter>(audit);
        builder.Services.AddScoped<IUserService, UserService>();
        builder.Services.AddScoped<AdminCookieEvents>();
        builder.Services.AddControllersWithViews();
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
        {
            options.LoginPath = "/login";
            options.AccessDeniedPath = "/access-denied";
            options.EventsType = typeof(AdminCookieEvents);
        });
        builder.Services.AddAdminApiAuthentication();
        app = builder.Build();

        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
            await db.Database.EnsureCreatedAsync();
            var users = scope.ServiceProvider.GetRequiredService<IUserService>();
            await users.SyncSystemAdminAsync(CancellationToken.None);
        }

        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        app.MapControllerRoute("areas", "{area:exists}/{controller=Home}/{action=Index}/{id?}");
        app.MapGet("/protected", () => Results.Ok()).RequireAuthorization();
        app.MapGet("/legacy-cookie", async (HttpContext context) =>
        {
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, "admin"), new Claim(ClaimTypes.Role, "Admin")],
                CookieAuthenticationDefaults.AuthenticationScheme);
            await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
        }).AllowAnonymous();
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false }) { BaseAddress = new Uri(address) };
    }

    public async Task DisposeAsync()
    {
        client.Dispose();
        await app.DisposeAsync();
        await connection.DisposeAsync();
    }

    [Fact]
    public async Task LoginAcceptsEnvSyncedAdminUsernameAndPassword()
    {
        using var login = await LoginAsync("admin", "web-test-admin-key");
        using var response = await client.GetAsync("/protected");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task IncorrectPasswordDoesNotCreateAnAuthenticatedSession()
    {
        using var login = await LoginAsync("admin", "incorrect-key");
        using var response = await client.GetAsync("/protected");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    }

    [Fact]
    public async Task PasswordRotationOnSyncRejectsPreviouslyIssuedCookies()
    {
        using var login = await LoginAsync("admin", "web-test-admin-key");
        using (var ok = await client.GetAsync("/protected"))
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        configuration["Admin:Password"] = "rotated-web-key";
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<IUserService>();
            await users.SyncSystemAdminAsync(CancellationToken.None);
        }

        using var response = await client.GetAsync("/protected");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    }

    [Fact]
    public async Task LegacyUserCookiesAreRejected()
    {
        using var login = await client.GetAsync("/legacy-cookie");
        using var response = await client.GetAsync("/protected");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    }

    [Fact]
    public async Task LoginRequiresAnAntiforgeryToken()
    {
        using var response = await client.PostAsync("/login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["username"] = "admin",
            ["password"] = "web-test-admin-key"
        }));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task LoginDoesNotRedirectToAnExternalReturnUrl()
    {
        using var response = await LoginAsync("admin", "web-test-admin-key", "https://untrusted.invalid/");
        Assert.Equal("/Dashboard", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task FailedLoginDoesNotRecordTheSuppliedSecretInTheAuditActor()
    {
        using var response = await LoginAsync("admin", "do-not-log-this-secret");
        Assert.Equal(("UserLoginFailed", "admin"), Assert.Single(audit.Entries));
    }

    private async Task<HttpResponseMessage> LoginAsync(string username, string password, string returnUrl = "/protected")
    {
        using var page = await client.GetAsync("/login");
        var html = await page.Content.ReadAsStringAsync();
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        return await client.PostAsync("/login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["username"] = username,
            ["password"] = password,
            ["returnUrl"] = returnUrl,
            ["__RequestVerificationToken"] = WebUtility.HtmlDecode(token)
        }));
    }

    private sealed class RecordingAuditWriter : IAuditLogWriter
    {
        public List<(string Action, string? Actor)> Entries { get; } = [];

        public Task WriteAsync(string action, string? actor = null, Guid? bucketId = null, Guid? objectId = null,
            Guid? objectVersionId = null, string? details = null, CancellationToken cancellationToken = default)
        {
            Entries.Add((action, actor));
            return Task.CompletedTask;
        }
    }
}
