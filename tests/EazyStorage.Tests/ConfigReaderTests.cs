using EazyStorage.Service.Configuration;
using Microsoft.Extensions.Configuration;
using MySqlConnector;
using Xunit;

namespace EazyStorage.Tests;

public sealed class ConfigReaderTests
{
    [Fact]
    public void MissingDatabaseSettingsUseDefaults()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:Password"] = "test-password"
            })
            .Build();

        var connection = new MySqlConnectionStringBuilder(ConfigReader.GetMariaDbConnectionString(configuration));

        Assert.Equal("db", connection.Server);
        Assert.Equal(3306u, connection.Port);
        Assert.Equal("eazystorage", connection.Database);
        Assert.Equal("root", connection.UserID);
        Assert.Equal("test-password", connection.Password);
    }

    [Fact]
    public void ExplicitDatabaseSettingsOverrideDefaults()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:Host"] = "custom-db",
                ["Database:Port"] = "3307",
                ["Database:Name"] = "custom-storage",
                ["Database:User"] = "storage-user",
                ["Database:Password"] = "test-password"
            })
            .Build();

        var connection = new MySqlConnectionStringBuilder(ConfigReader.GetMariaDbConnectionString(configuration));

        Assert.Equal("custom-db", connection.Server);
        Assert.Equal(3307u, connection.Port);
        Assert.Equal("custom-storage", connection.Database);
        Assert.Equal("storage-user", connection.UserID);
        Assert.Equal("test-password", connection.Password);
    }

    [Fact]
    public void MissingPasswordIsRejected()
    {
        var configuration = new ConfigurationBuilder().Build();

        var exception = Assert.Throws<InvalidOperationException>(() => ConfigReader.GetMariaDbConnectionString(configuration));

        Assert.Equal("Database:Password is required.", exception.Message);
    }
}
