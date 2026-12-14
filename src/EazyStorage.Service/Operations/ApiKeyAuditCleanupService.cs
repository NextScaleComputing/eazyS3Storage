using EazyStorage.Infrastructure.Data;
using EazyStorage.Service.Core.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Operations;

public sealed class ApiKeyAuditCleanupService(
    IServiceScopeFactory scopeFactory,
    ILogger<ApiKeyAuditCleanupService> logger,
    IClusterLeaseService? leaseService = null) : BackgroundService
{
    public const string LeaseName = "audit-cleanup";

    public async Task<int> PurgeAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        var cutoff = DateTime.UtcNow.AddDays(-ApiKeyActivity.RetentionDays);
        return await db.AuditLogs.Where(ApiKeyActivity.IsActivity)
            .Where(entry => entry.OccurredUtc < cutoff)
            .ExecuteDeleteAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        try
        {
            do
            {
                try
                {
                    await RunIfLeaderAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    logger.LogError(exception, "API-key audit cleanup failed; it will be retried on the next pass.");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task RunIfLeaderAsync(CancellationToken cancellationToken)
    {
        if (leaseService is null)
        {
            await ExecutePurgeAsync(cancellationToken);
            return;
        }

        var lease = await leaseService.TryAcquireAsync(LeaseName, TimeSpan.FromMinutes(10), cancellationToken);
        if (lease is null) return;
        try
        {
            await ExecutePurgeAsync(cancellationToken);
        }
        finally
        {
            await leaseService.ReleaseAsync(lease, CancellationToken.None);
        }
    }

    private async Task ExecutePurgeAsync(CancellationToken cancellationToken)
    {
        var deleted = await PurgeAsync(cancellationToken);
        logger.LogInformation("Removed {Count} API-key activity logs older than {RetentionDays} days.",
            deleted, ApiKeyActivity.RetentionDays);
    }
}
