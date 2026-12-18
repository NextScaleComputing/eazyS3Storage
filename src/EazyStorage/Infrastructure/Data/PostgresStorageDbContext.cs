using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Infrastructure.Data;

public sealed class PostgresStorageDbContext(DbContextOptions<PostgresStorageDbContext> options)
    : StorageDbContext(options)
{
    protected override bool UseMySqlIndexPrefixLength => false;
}
