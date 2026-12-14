using Microsoft.Extensions.Configuration;
using MySqlConnector;

namespace EazyStorage.Service.Configuration;

public static class ConfigReader
{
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

    private static string GetRequiredValue(IConfigurationSection section, string key)
    {
        var value = section[key];
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException($"{section.Path}:{key} is required.");

        return value;
    }
}
