using EazyStorage.Service.Areas.AdminAPI.Controllers;
using EazyStorage.Service.Authentication;
using EazyStorage.Service.Documentation;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.Swagger;
using Xunit;

namespace EazyStorage.Tests;

public sealed class SwaggerTests
{
    [Fact]
    public async Task DocumentIncludesOnlyManagementEndpointsAndAdminKeySecurity()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddControllers().AddApplicationPart(typeof(BucketsController).Assembly);
        builder.Services.AddManagementSwagger();
        await using var app = builder.Build();
        var document = app.Services.GetRequiredService<ISwaggerProvider>().GetSwagger("v1");
        Assert.NotEmpty(document.Paths);
        Assert.All(document.Paths.Keys, path => Assert.StartsWith("/api/", path));
        Assert.Contains("/api/buckets", document.Paths.Keys);
        Assert.Contains("/api/buckets/{id}/quota", document.Paths.Keys);
        Assert.Contains("/api/buckets/{id}/objects", document.Paths.Keys);
        Assert.Contains("/api/buckets/{id}/recycle-bin", document.Paths.Keys);
        Assert.Contains("/api/buckets/{id}/recycle-bin/{objectId}/restore", document.Paths.Keys);
        Assert.Contains("/api/buckets/{bucketId}/objects/{objectId}/protection", document.Paths.Keys);
        Assert.Contains("/api/apikeys", document.Paths.Keys);
        Assert.Contains("/api/users", document.Paths.Keys);
        Assert.Contains("/api/monitoring/overview", document.Paths.Keys);
        Assert.Contains("/api/monitoring/health", document.Paths.Keys);
        Assert.Contains("/api/monitoring/disk", document.Paths.Keys);
        Assert.Contains("/api/monitoring/storage", document.Paths.Keys);
        Assert.Contains("/api/monitoring/cleanup", document.Paths.Keys);
        Assert.Contains("/api/monitoring/cleanup/run", document.Paths.Keys);
        Assert.Contains("/api/audit", document.Paths.Keys);
        Assert.Contains("/api/operations/dr/readiness", document.Paths.Keys);
        Assert.Contains("/api/operations/scrub", document.Paths.Keys);
        Assert.DoesNotContain("/api/provisioning", document.Paths.Keys);
        var security = Assert.Single(document.Components.SecuritySchemes);
        Assert.Equal(AdminApiAuthentication.Scheme, security.Key);
        Assert.Equal(SecuritySchemeType.Http, security.Value.Type);
        Assert.Equal("bearer", security.Value.Scheme);
        Assert.NotEmpty(document.SecurityRequirements);
        Assert.Equal(AdminApiAuthentication.Scheme, Assert.Single(Assert.Single(document.SecurityRequirements)).Key.Reference.Id);
        Assert.Empty(document.Paths["/api/buckets"].Operations[OperationType.Post].Security);
        Assert.All(document.Paths.Values.SelectMany(path => path.Operations.Values), operation =>
        {
            Assert.False(string.IsNullOrWhiteSpace(operation.Summary));
            Assert.Contains("401", operation.Responses.Keys);
        });
        Assert.Contains("quotaGB", document.Components.Schemas["UpdateBucketQuotaRequest"].Properties.Keys);
        Assert.Contains("reason", document.Components.Schemas["UpdateObjectProtectionViewModel"].Properties.Keys);
        Assert.DoesNotContain("/{bucket}", document.Paths.Keys);
    }
}
