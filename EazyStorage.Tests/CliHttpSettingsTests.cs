using System.Reflection;
using Xunit;

namespace EazyStorage.Tests;

public sealed class CliHttpSettingsTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void OptionsUseExplicitInsecureHttpSetting(bool? configuredValue, bool expected)
    {
        var assembly = Assembly.Load("EazySpace.CLI.Testing");
        var settingsType = assembly.GetType("S3Settings", throwOnError: true)!;
        var settings = Activator.CreateInstance(settingsType,
            ["http://192.168.10.11/", null, null, null, configuredValue]);
        var provisioningType = assembly.GetType("ProvisioningSettings", throwOnError: true)!;
        var provisioning = Activator.CreateInstance(provisioningType,
            ["test-admin-key"]);
        var optionsType = assembly.GetType("TestOptions", throwOnError: true)!;

        var options = optionsType.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [Array.Empty<string>(), settings, provisioning]);

        Assert.Equal(expected, optionsType.GetProperty("AllowInsecureHttp")!.GetValue(options));
    }
}
