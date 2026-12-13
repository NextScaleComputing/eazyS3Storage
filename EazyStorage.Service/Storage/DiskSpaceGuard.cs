using EazyStorage.Service.Configuration;
using EazyStorage.Service.Core.Models;
using Microsoft.Extensions.Options;

namespace EazyStorage.Service.Storage;

public sealed record DiskSpaceStatus(string State, string Message, StorageVolumeCapacity? Capacity, long MinimumFreeBytes, int WarningFreePercent);

public sealed class DiskSpaceGuard(IStorageVolumeReader volumes, IOptions<DiskSpaceOptions> options)
{
    private readonly SemaphoreSlim writeGate = new(1, 1);

    public DiskSpaceStatus GetStatus()
    {
        var policy = options.Value;
        try
        {
            var capacity = volumes.Read();
            if (capacity.TotalBytes <= 0 || capacity.AvailableBytes < 0)
                throw new IOException("The storage volume reported invalid capacity.");
            var state = capacity.AvailableBytes <= policy.MinimumFreeBytes ? "Critical"
                : (double)capacity.AvailableBytes / capacity.TotalBytes * 100 < policy.WarningFreePercent ? "Warning" : "Healthy";
            return new(state, state == "Critical" ? "Uploads are blocked: the disk reserve has been reached."
                : state == "Warning" ? "Available disk space is below the warning threshold." : "Disk space is available.", capacity,
                policy.MinimumFreeBytes, policy.WarningFreePercent);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new("Unavailable", "Disk capacity is unavailable; uploads are blocked.", null, policy.MinimumFreeBytes, policy.WarningFreePercent);
        }
    }

    public void EnsureAvailable(long requiredBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(requiredBytes);
        var status = GetStatus();
        if (status.Capacity is not { } capacity || capacity.AvailableBytes <= status.MinimumFreeBytes
            || requiredBytes > capacity.AvailableBytes - status.MinimumFreeBytes)
            throw new StorageDiskSpaceException($"Insufficient storage. {status.Message} Required reserve: {status.MinimumFreeBytes:N0} bytes.");
    }

    public async ValueTask WriteAsync(Stream output, ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken)
    {
        await writeGate.WaitAsync(cancellationToken);
        try
        {
            EnsureAvailable(buffer.Length);
            await output.WriteAsync(buffer, cancellationToken);
            // Flush before releasing the gate so concurrent application writers see allocated space.
            await output.FlushAsync(cancellationToken);
        }
        finally { writeGate.Release(); }
    }
}
