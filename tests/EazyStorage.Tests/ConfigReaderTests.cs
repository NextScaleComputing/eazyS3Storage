using EazyStorage.Infrastructure.Data;
using EazyStorage.Service.Configuration;
using Microsoft.Extensions.Configuration;
using MySqlConnector;
using Npgsql;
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

    [Fact]
    public void MissingProviderDefaultsToMariaDb()
    {
        var configuration = new ConfigurationBuilder().Build();
        Assert.Equal(DatabaseProvider.MariaDb, ConfigReader.GetDatabaseProvider(configuration));
    }

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("postgres")]
    [InlineData("Npgsql")]
    public void PostgresProviderAliasesAreParsed(string providerName)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Database:Provider"] = providerName })
            .Build();

        Assert.Equal(DatabaseProvider.PostgreSql, ConfigReader.GetDatabaseProvider(configuration));
    }

    [Fact]
    public void UnsupportedProviderIsRejected()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Database:Provider"] = "Oracle" })
            .Build();

        Assert.Throws<InvalidOperationException>(() => ConfigReader.GetDatabaseProvider(configuration));
    }

    [Fact]
    public void PostgresDefaultsAndOverridesWork()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:Provider"] = "PostgreSql",
                ["Database:Password"] = "pg-secret"
            })
            .Build();

        var connection = new NpgsqlConnectionStringBuilder(ConfigReader.GetPostgresConnectionString(configuration));
        Assert.Equal("postgres", connection.Host);
        Assert.Equal(5432, connection.Port);
        Assert.Equal("eazystorage", connection.Database);
        Assert.Equal("eazystorage", connection.Username);
        Assert.Equal("pg-secret", connection.Password);
        Assert.Equal(SslMode.Prefer, connection.SslMode);
    }

    [Fact]
    public void MigrationOptionsDefaultToDisabled()
    {
        var configuration = new ConfigurationBuilder().Build();
        var options = ConfigReader.GetMariaDbMigrationOptions(configuration);

        Assert.False(options.Enabled);
        Assert.Equal(3306u, options.SourcePort);
    }
}
