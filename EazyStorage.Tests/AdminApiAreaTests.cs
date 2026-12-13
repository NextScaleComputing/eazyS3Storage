using System.Net;
using System.Text.RegularExpressions;
using EazyStorage.Service.Areas.AdminAPI.Controllers;
using EazyStorage.Service.Authentication;
using EazyStorage.Service.Core.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ActionConstraints;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace EazyStorage.Tests;

public sealed class AdminApiAreaTests : IAsyncLifetime
{
    private WebApplication app = null!;
    private HttpClient client = null!;
    private string? selectedAction;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = Array.Empty<string>() });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddControllers().AddApplicationPart(typeof(BucketsController).Assembly);
        builder.Services.AddAdminApiAuthentication();
        builder.Services.RemoveAll<IAdminCredentialValidator>();
        builder.Services.AddSingleton<IAdminCredentialValidator, RejectCredentials>();
        builder.Services.AddSingleton<IObjectStorage, MemoryObjectStorage>();
        builder.Services.AddDataProtection();
        app = builder.Build();
        app.UseRouting();
        app.Use(async (context, next) =>
        {
            selectedAction = context.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>()?.ActionName;
            await next(context);
        });
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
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
    public async Task EveryAdminActionBelongsToAdminApiAndRejectsAnonymousRequests()
    {
        var actions = AdminActions();
        Assert.Equal(new[] { "ApiKeys", "Audit", "Buckets", "Cluster", "Monitoring", "ObjectProtection", "Operations", "Users" },
            actions.Select(x => x.ControllerName).Distinct().OrderBy(x => x).ToArray());
        foreach (var action in actions)
        {
            Assert.Equal("AdminAPI", action.RouteValues["area"]);
            Assert.Contains(action.EndpointMetadata.OfType<AuthorizeAttribute>(), x => x.Policy == AdminApiAuthentication.Policy);
            Assert.DoesNotContain(action.EndpointMetadata, x => x is AllowAnonymousAttribute);
            var path = "/" + Regex.Replace(action.AttributeRouteInfo!.Template!, @"\{[^}]+\}", Guid.NewGuid().ToString());
            var methods = action.ActionConstraints!.OfType<HttpMethodActionConstraint>().SelectMany(x => x.HttpMethods);
            foreach (var method in methods)
            {
                using var request = new HttpRequestMessage(new HttpMethod(method), path);
                using var response = await client.SendAsync(request);
                Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
                Assert.Contains(response.Headers.WwwAuthenticate, x => x.Scheme == "Basic");
                Assert.False(response.Headers.Contains("Location"));
            }
        }
    }

    [Theory]
    [InlineData("Buckets", "buckets")]
    [InlineData("Users", "users")]
    [InlineData("ApiKeys", "apikeys")]
    public void CreatedResourceLinksKeepExistingApiPaths(string controller, string segment)
    {
        var id = Guid.NewGuid();
        var links = app.Services.GetRequiredService<LinkGenerator>();
        var path = links.GetPathByAction("Get", controller, new { area = "AdminAPI", id });
        Assert.Equal($"/api/{segment}/{id}", path);
    }

    [Fact]
    public async Task RecyclePurgeRouteSelectsAdminActionRatherThanS3()
    {
        using var response = await client.DeleteAsync($"/api/buckets/{Guid.NewGuid()}/recycle-bin?key=integration-test.txt");
        Assert.Equal("PurgeRecycledObject", selectedAction);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains(response.Headers.WwwAuthenticate, x => x.Scheme == "Basic");
    }

    [Fact]
    public async Task MissingAdminEndpointDoesNotReturnS3AuthenticationError()
    {
        using var response = await client.DeleteAsync($"/api/buckets/{Guid.NewGuid()}/not-deployed?key=integration-test.txt");
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain("AWS Signature Version 4", body);
    }

    [Fact]
    public void S3ControllersRemainOutsideAdminApi()
    {
        var actions = app.Services.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items
            .OfType<ControllerActionDescriptor>().Where(x => x.ControllerName == "S3Protocol").ToArray();
        Assert.NotEmpty(actions);
        Assert.All(actions, action =>
        {
            Assert.False(action.RouteValues.TryGetValue("area", out var area) && area == "AdminAPI");
            Assert.DoesNotContain(action.EndpointMetadata.OfType<AuthorizeAttribute>(), x => x.Policy == AdminApiAuthentication.Policy);
        });
    }

    private ControllerActionDescriptor[] AdminActions() => app.Services.GetRequiredService<IActionDescriptorCollectionProvider>()
        .ActionDescriptors.Items.OfType<ControllerActionDescriptor>()
        .Where(x => x.ControllerTypeInfo.Namespace == typeof(BucketsController).Namespace).ToArray();

    private sealed class RejectCredentials : IAdminCredentialValidator
    {
        public Task<bool> ValidateAsync(string adminKey, CancellationToken cancellationToken) => Task.FromResult(false);
    }
}
