using EazyStorage.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace EazyStorage.Service.Configuration;

public sealed class StorageDbContextFactory : IDesignTimeDbContextFactory<StorageDbContext>
{
    public StorageDbContext CreateDbContext(string[] args)
    {
        var configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true)
            .AddEnvironmentVariables()
            .Build();
        var connection = Environment.GetEnvironmentVariable("EAZYSTORAGE_MIGRATION_CONNECTION")
            ?? ConfigReader.GetMariaDbConnectionString(configuration);
        return new StorageDbContext(new DbContextOptionsBuilder<StorageDbContext>()
            .UseLazyLoadingProxies()
            .UseMySql(connection, new MariaDbServerVersion(new Version(11, 4, 0)))
            .Options);
    }
}
