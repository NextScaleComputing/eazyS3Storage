using EazyStorage.Infrastructure.Data;
using Microsoft.Extensions.Configuration;
using MySqlConnector;
using Npgsql;

namespace EazyStorage.Service.Configuration;

public static class ConfigReader
{
    public static DatabaseProvider GetDatabaseProvider(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var raw = configuration["Database:Provider"];
        if (string.IsNullOrWhiteSpace(raw)
            || raw.Equals("MariaDb", StringComparison.OrdinalIgnoreCase)
            || raw.Equals("MySql", StringComparison.OrdinalIgnoreCase))
        {
            return DatabaseProvider.MariaDb;
        }

        if (raw.Equals("PostgreSql", StringComparison.OrdinalIgnoreCase)
            || raw.Equals("Postgres", StringComparison.OrdinalIgnoreCase)
            || raw.Equals("Npgsql", StringComparison.OrdinalIgnoreCase))
        {
            return DatabaseProvider.PostgreSql;
        }

        throw new InvalidOperationException($"Unsupported Database:Provider '{raw}'. Expected 'MariaDb' or 'PostgreSql'.");
    }

    public static string GetConnectionString(IConfiguration configuration, DatabaseProvider provider) =>
        provider switch
        {
            DatabaseProvider.MariaDb => GetMariaDbConnectionString(configuration),
            DatabaseProvider.PostgreSql => GetPostgresConnectionString(configuration),
            _ => throw new InvalidOperationException($"Unsupported database provider '{provider}'.")
        };

    public static string GetMariaDbConnectionString(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var database = configuration.GetSection("Database");
        return new MySqlConnectionStringBuilder
        {
            Server = database["Host"] ?? "db",
            Port = database.GetValue<uint>("Port", 3306),
            Database = database["Name"] ?? "eazystorage",
            UserID = database["User"] ?? "root",
            Password = GetRequiredValue(database, "Password")
        }.ConnectionString;
    }

    public static string GetPostgresConnectionString(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var database = configuration.GetSection("Database");
        var sslMode = Enum.TryParse<SslMode>(database["SslMode"], ignoreCase: true, out var parsedSsl)
            ? parsedSsl
            : SslMode.Prefer;

        return new NpgsqlConnectionStringBuilder
        {
            Host = database["Host"] ?? "postgres",
            Port = database.GetValue<int>("Port", 5432),
            Database = database["Name"] ?? "eazystorage",
            Username = database["User"] ?? "eazystorage",
            Password = GetRequiredValue(database, "Password"),
            SslMode = sslMode,
            MaxPoolSize = Math.Clamp(database.GetValue<int>("MaxPoolSize", 100), 1, 1000),
            CommandTimeout = Math.Clamp(database.GetValue<int>("CommandTimeoutSeconds", 30), 5, 600)
        }.ConnectionString;
    }

    public static MariaDbMigrationOptions GetMariaDbMigrationOptions(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return configuration.GetSection(MariaDbMigrationOptions.SectionName).Get<MariaDbMigrationOptions>()
            ?? new MariaDbMigrationOptions();
    }

    private static string GetRequiredValue(IConfigurationSection section, string key)
    {
        var value = section[key];
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException($"{section.Path}:{key} is required.");

        return value;
    }
}
