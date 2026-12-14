using EazyStorage.Service.Configuration;
using EazyStorage.Service.Core.Interfaces;
using Microsoft.Extensions.Options;

namespace EazyStorage.Service.Storage;

public sealed class RecycleBinCleanupService(
    StorageCleanupRunner runner,
    IOptions<RecycleBinOptions> options,
    ILogger<RecycleBinCleanupService> logger,
    IClusterLeaseService? leaseService = null) : BackgroundService
{
    public const string LeaseName = "recycle-cleanup";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(options.Value.CleanupIntervalMinutes));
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
                    logger.LogError(exception, "Recycle-bin cleanup failed; it will be retried on the next pass.");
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
            await runner.RunAsync(cancellationToken);
            return;
        }

        var lease = await leaseService.TryAcquireAsync(LeaseName, TimeSpan.FromMinutes(10), cancellationToken);
        if (lease is null) return;
        try
        {
            await runner.RunAsync(cancellationToken);
        }
        finally
        {
            await leaseService.ReleaseAsync(lease, CancellationToken.None);
        }
    }
}
