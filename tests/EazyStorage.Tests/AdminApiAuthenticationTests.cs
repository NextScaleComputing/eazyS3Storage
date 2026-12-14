using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using EazyStorage.Service.Authentication;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace EazyStorage.Tests;

public sealed class AdminApiAuthenticationTests : IAsyncLifetime
{
    private IConfiguration configuration = null!;
    private WebApplication app = null!;
    private HttpClient client = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = Array.Empty<string>() });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["APIKey"] = "existing:admin-key" });
        configuration = builder.Configuration;
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie();
        builder.Services.AddAdminApiAuthentication();
        app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapPost("/api/provisioning", (HttpContext context) => Results.Json(new
        {
            Name = context.User.Identity!.Name,
            Id = context.User.FindFirstValue(ClaimTypes.NameIdentifier),
            IsAdmin = context.User.IsInRole("Admin")
        })).RequireAuthorization(AdminApiAuthentication.Policy);
        app.MapGet("/api/buckets", () => Results.Ok()).RequireAuthorization(AdminApiAuthentication.Policy);
        app.MapGet("/cookie-login", async (HttpContext context) =>
        {
            var identity = new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "cookie-user"), new Claim(ClaimTypes.Role, "Admin") },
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
    }

    [Fact]
    public async Task ConfiguredAdminKeyAuthenticatesWithoutDatabaseUsers()
    {
        using var response = await ProvisionAsync("Bearer existing:admin-key");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var principal = await response.Content.ReadFromJsonAsync<PrincipalResponse>();
        Assert.NotNull(principal);
        Assert.Equal("admin", principal.Id);
        Assert.Equal("admin", principal.Name);
        Assert.True(principal.IsAdmin);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Bearer token")]
    [InlineData("Basic invalid-base64!")]
    [InlineData("Basic /w==")]
    [InlineData("Basic bm9jb2xvbg==")]
    [InlineData("Basic Og==")]
    public async Task MissingOrMalformedCredentialsReturn401(string? header)
    {
        using var response = await ProvisionAsync(header);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains(response.Headers.WwwAuthenticate, x => x.Scheme == "Basic");
        Assert.True(response.Headers.CacheControl!.NoStore);
        Assert.False(response.Headers.Contains("Location"));
    }

    [Theory]
    [InlineData("unknown-user", "existing:admin-key")]
    [InlineData("admin", "wrong-key")]
    [InlineData("admin", "")]
    public async Task InvalidBasicAdminKeysAreRejected(string name, string password)
    {
        using var response = await ProvisionAsync(Basic(name, password));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task AdminKeyRotationTakesEffectOnTheNextRequest()
    {
        using var first = await ProvisionAsync(Basic("admin", "existing:admin-key"));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        configuration["APIKey"] = "rotated-admin-key";
        using var oldKey = await ProvisionAsync(Basic("admin", "existing:admin-key"));
        Assert.Equal(HttpStatusCode.Unauthorized, oldKey.StatusCode);
        using var newKey = await ProvisionAsync(Basic("admin", "rotated-admin-key"));
        Assert.Equal(HttpStatusCode.OK, newKey.StatusCode);
    }

    [Fact]
    public async Task CookieAuthenticationCannotBypassAdminBasic()
    {
        using var login = await client.GetAsync("cookie-login");
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        using var response = await ProvisionAsync(null);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task OtherAdminEndpointsUseTheSameConfiguredKey()
    {
        using var userRequest = new HttpRequestMessage(HttpMethod.Get, "api/buckets");
        userRequest.Headers.TryAddWithoutValidation("Authorization", Basic("admin", "existing:admin-key"));
        using var allowed = await client.SendAsync(userRequest);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        using var managementRequest = new HttpRequestMessage(HttpMethod.Get, "api/buckets");
        managementRequest.Headers.TryAddWithoutValidation("Authorization", Basic("admin", "fixed-password"));
        using var denied = await client.SendAsync(managementRequest);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
    }

    private async Task<HttpResponseMessage> ProvisionAsync(string? header)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/provisioning");
        if (header is not null)
            request.Headers.TryAddWithoutValidation("Authorization", header);
        return await client.SendAsync(request);
    }

    private static string Basic(string userName, string password) =>
        "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{userName}:{password}"));

    private sealed record PrincipalResponse(string Name, string Id, bool IsAdmin);

}
