using EazyStorage.Service.Configuration;
using Microsoft.Extensions.Options;

namespace EazyStorage.Service.Storage;

public sealed class DiskSpaceMonitor(DiskSpaceGuard guard, IOptions<DiskSpaceOptions> options, ILogger<DiskSpaceMonitor> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        string? previous = null;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.Value.CheckIntervalSeconds));
        do
        {
            var status = guard.GetStatus();
            if (status.State != previous)
            {
                var level = status.State is "Critical" or "Unavailable" ? LogLevel.Error
                    : status.State == "Warning" ? LogLevel.Warning : LogLevel.Information;
                logger.Log(level, "Storage disk status changed to {State}. AvailableBytes={AvailableBytes}; MinimumFreeBytes={MinimumFreeBytes}. {Message}",
                    status.State, status.Capacity?.AvailableBytes, status.MinimumFreeBytes, status.Message);
                previous = status.State;
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
