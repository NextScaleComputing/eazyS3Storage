using EazyStorage.Service.Core.Models;

namespace EazyStorage.Service.Core.Interfaces;

public interface IClusterLeaseService
{
    Task<ClusterLeaseHandle?> TryAcquireAsync(string leaseName, TimeSpan duration, CancellationToken cancellationToken);
    Task<bool> RenewAsync(ClusterLeaseHandle lease, TimeSpan duration, CancellationToken cancellationToken);
    Task ReleaseAsync(ClusterLeaseHandle lease, CancellationToken cancellationToken);
}
