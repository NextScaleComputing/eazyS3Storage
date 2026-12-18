using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace EazyStorage.Infrastructure.Data;

public sealed class PostgresStorageDbContextFactory : IDesignTimeDbContextFactory<PostgresStorageDbContext>
{
    public PostgresStorageDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("EAZYSTORAGE_PG_DESIGN_CONNECTION")
            ?? "Host=127.0.0.1;Port=5432;Database=eazystorage;Username=eazystorage;Password=design-time-placeholder";

        var optionsBuilder = new DbContextOptionsBuilder<PostgresStorageDbContext>()
            .UseNpgsql(connectionString);

        return new PostgresStorageDbContext(optionsBuilder.Options);
    }
}
