using Microsoft.Extensions.Diagnostics.HealthChecks;
using EazyStorage.Service.Storage;

namespace EazyStorage.Service.HealthChecks;

internal sealed class LocalStorageHealthCheck(IWebHostEnvironment environment, DiskSpaceGuard disk) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        var storageRoot = Path.Combine(environment.ContentRootPath, "data");
        var probePath = Path.Combine(storageRoot, $".health-{Guid.NewGuid():N}.tmp");

        try
        {
            var status = disk.GetStatus();
            var data = new Dictionary<string, object>
            {
                ["state"] = status.State,
                ["minimumFreeBytes"] = status.MinimumFreeBytes
            };
            if (status.Capacity is { } capacity)
            {
                data["availableBytes"] = capacity.AvailableBytes;
                data["totalBytes"] = capacity.TotalBytes;
                data["volume"] = capacity.Volume;
            }
            if (status.State is "Critical" or "Unavailable")
                return HealthCheckResult.Unhealthy(status.Message, data: data);
            Directory.CreateDirectory(storageRoot);
            await File.WriteAllTextAsync(probePath, string.Empty, cancellationToken);
            return status.State == "Warning"
                ? HealthCheckResult.Degraded(status.Message, data: data)
                : HealthCheckResult.Healthy("Local storage is writable and has sufficient free space.", data);
        }
        catch (IOException ex)
        {
            return HealthCheckResult.Unhealthy("Local storage is unavailable.", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            return HealthCheckResult.Unhealthy("Local storage is unavailable.", ex);
        }
        finally
        {
            try { if (File.Exists(probePath)) File.Delete(probePath); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
    }
}
