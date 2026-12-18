using EazyStorage.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace EazyStorage.Service.HealthChecks;

internal sealed class MariaDbHealthCheck(IServiceScopeFactory scopeFactory) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        var engineName = db.Database.IsNpgsql() ? "PostgreSQL" : "MariaDB";

        return await db.Database.CanConnectAsync(cancellationToken)
            ? HealthCheckResult.Healthy($"{engineName} is reachable.")
            : HealthCheckResult.Unhealthy($"{engineName} is unavailable.");
    }
}
