using EazyStorage.Infrastructure.Data;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Core.Interfaces;
using EazyStorage.Service.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace EazyStorage.Service.Cluster;

public sealed class ClusterLeaseService(
    IServiceScopeFactory scopeFactory,
    IOptions<ClusterOptions> clusterOptions) : IClusterLeaseService
{
    public async Task<ClusterLeaseHandle?> TryAcquireAsync(
        string leaseName,
        TimeSpan duration,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leaseName);
        var owner = clusterOptions.Value.GetEffectiveNodeId();
        var token = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var expires = now.Add(duration);

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StorageDbContext>();

        var updated = await db.ClusterLeases
            .Where(x => x.Name == leaseName && (x.ExpiresUtc <= now || x.OwnerNodeId == owner))
            .ExecuteUpdateAsync(set => set
                .SetProperty(x => x.OwnerNodeId, owner)
                .SetProperty(x => x.LeaseToken, token)
                .SetProperty(x => x.AcquiredUtc, now)
                .SetProperty(x => x.ExpiresUtc, expires), cancellationToken);

        if (updated > 0)
            return new ClusterLeaseHandle(leaseName, owner, token, expires);

        if (await db.ClusterLeases.AsNoTracking().AnyAsync(x => x.Name == leaseName, cancellationToken))
            return null;

        try
        {
            db.ClusterLeases.Add(new ClusterLease
            {
                Name = leaseName,
                OwnerNodeId = owner,
                LeaseToken = token,
                AcquiredUtc = now,
                ExpiresUtc = expires
            });
            await db.SaveChangesAsync(cancellationToken);
            return new ClusterLeaseHandle(leaseName, owner, token, expires);
        }
        catch (DbUpdateException)
        {
            return null;
        }
    }

    public async Task<bool> RenewAsync(
        ClusterLeaseHandle lease,
        TimeSpan duration,
        CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var expires = now.Add(duration);
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        var updated = await db.ClusterLeases
            .Where(x => x.Name == lease.Name && x.OwnerNodeId == lease.OwnerNodeId && x.LeaseToken == lease.LeaseToken)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.ExpiresUtc, expires), cancellationToken);
        return updated > 0;
    }

    public async Task ReleaseAsync(ClusterLeaseHandle lease, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        await db.ClusterLeases
            .Where(x => x.Name == lease.Name && x.OwnerNodeId == lease.OwnerNodeId && x.LeaseToken == lease.LeaseToken)
            .ExecuteDeleteAsync(cancellationToken);
    }
}
