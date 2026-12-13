using EazyStorage.Service.Configuration;
using EazyStorage.Service.Authentication;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace EazyStorage.Tests;

public sealed class AuthenticationSecurityTests
{
    [Theory]
    [InlineData("Production", true, true)]
    [InlineData("Production", false, false)]
    [InlineData("Development", true, false)]
    [InlineData("Staging", false, false)]
    public void DatabaseResetIsProhibitedInProduction(string environment, bool reset, bool shouldThrow)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:ResetOnStartup"] = reset.ToString()
        }).Build();
        var host = new TestEnvironment { EnvironmentName = environment };
        if (shouldThrow)
        {
            var exception = Assert.Throws<InvalidOperationException>(() => DatabaseStartupSafety.Validate(host, configuration));
            Assert.Contains("prohibited in Production", exception.Message);
        }
        else
            DatabaseStartupSafety.Validate(host, configuration);
    }

    [Theory]
    [InlineData(null, "admin", false)]
    [InlineData("", "admin", false)]
    [InlineData("   ", "admin", false)]
    [InlineData("test-key", "wrong-key", false)]
    [InlineData("test-key", " test-key ", false)]
    [InlineData("test-key", "", false)]
    [InlineData("test-key", "test-key", true)]
    public async Task AdminKeyValidationRequiresAnExactConfiguredKey(string? configuredKey, string suppliedKey, bool valid)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["AdminKey"] = configuredKey }).Build();
        var validator = new AdminCredentialValidator(configuration);
        Assert.Equal(valid, await validator.ValidateAsync(suppliedKey, CancellationToken.None));
    }

    [Theory]
    [InlineData("test-password", "test-password", true)]
    [InlineData("test-password", "wrong-password", false)]
    [InlineData("test-password", " test-password ", false)]
    [InlineData("", "legacy-key", false)]
    [InlineData("   ", "legacy-key", false)]
    [InlineData("test-password", "legacy-key", false)]
    public async Task AdminPasswordTakesPrecedenceOverLegacyAdminKey(string password, string suppliedKey, bool valid)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Admin:Password"] = password,
            ["AdminKey"] = "legacy-key"
        }).Build();
        var validator = new AdminCredentialValidator(configuration);
        Assert.Equal(valid, await validator.ValidateAsync(suppliedKey, CancellationToken.None));
    }

    [Fact]
    public async Task AdminPasswordOverrideReplacesTheAppsettingsPassword()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Admin:Password"] = "file-password" })
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Admin:Password"] = "override-password" })
            .Build();
        var validator = new AdminCredentialValidator(configuration);
        Assert.True(await validator.ValidateAsync("override-password", CancellationToken.None));
    }

    [Fact]
    public async Task ApiKeyTakesPrecedenceAndFallsBackToDefault()
    {
        var configured = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["APIKey"] = "custom-api-key" })
            .Build();
        Assert.True(await new AdminCredentialValidator(configured).ValidateAsync("custom-api-key", CancellationToken.None));

        var empty = new ConfigurationBuilder().Build();
        Assert.True(await new AdminCredentialValidator(empty).ValidateAsync(AdminCredentialValidator.DefaultApiKey, CancellationToken.None));
    }

    [Fact]
    public async Task BlankApiKeyFallsBackToAdminPassword()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["APIKey"] = "",
                ["Admin:Password"] = "env-admin-password"
            })
            .Build();
        var validator = new AdminCredentialValidator(configuration);
        Assert.True(await validator.ValidateAsync("env-admin-password", CancellationToken.None));
        Assert.False(await validator.ValidateAsync(AdminCredentialValidator.DefaultApiKey, CancellationToken.None));
    }

    private sealed class TestEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ApplicationName { get; set; } = "EazyStorage.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
