using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using EazyStorage.Service.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace EazyStorage.Tests;

public sealed class VersionApiTests : IAsyncLifetime
{
    private WebApplication app = null!;
    private HttpClient client = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = Array.Empty<string>() });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddControllers().AddApplicationPart(typeof(VersionController).Assembly);
        builder.Services.AddAuthentication();
        builder.Services.AddAuthorization(options =>
            options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
        app = builder.Build();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = new Uri(address) };
    }

    public async Task DisposeAsync()
    {
        client.Dispose();
        await app.DisposeAsync();
    }

    [Fact]
    public async Task GetReturnsCompiledVersionWithoutAuthentication()
    {
        using var response = await client.GetAsync("/api/version");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadFromJsonAsync<Dictionary<string, string>>();
        Assert.NotNull(body);
        var version = Assert.Single(body);
        Assert.Equal("version", version.Key);
        Assert.Equal(typeof(VersionController).Assembly.GetName().Version!.ToString(), version.Value);
        Assert.Matches(@"^\d{4}\.\d{1,2}\.\d{1,2}\.\d{1,2}$", version.Value);
        Assert.True(DateTime.TryParseExact(version.Value, "yyyy.M.d.H", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out _));
    }

    [Fact]
    public async Task RepeatedRequestsReturnTheSameBuildVersion()
    {
        var first = await client.GetStringAsync("/api/version");
        var second = await client.GetStringAsync("/api/version");
        Assert.Equal(first, second);
    }
}
