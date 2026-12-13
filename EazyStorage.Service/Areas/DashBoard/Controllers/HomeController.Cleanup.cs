using EazyStorage.Service.Authentication;
using EazyStorage.Service.Configuration;
using EazyStorage.Service.ViewModels.Dashboard;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace EazyStorage.Service.Areas.DashBoard.Controllers;

public partial class HomeController
{
    [Authorize(Roles = RoleNames.Admin)]
    [HttpGet("/Dashboard/CleanUp")]
    public async Task<IActionResult> Cleanup([FromServices] IOptions<RecycleBinOptions> recycle,
        [FromServices] IOptions<VersionRetentionOptions> retention, CancellationToken cancellationToken)
    {
        var cutoff = DateTime.UtcNow.AddDays(-recycle.Value.RetentionDays);
        var expired = Db.Objects.IgnoreQueryFilters().Where(x => !x.IsProtected && x.DeletedUtc != null && x.DeletedUtc <= cutoff);
        return View("CleanUp", new DashboardViewModel
        {
            Cleanup = new CleanupMonitoringViewModel
            {
                ExpiredObjects = await expired.CountAsync(cancellationToken),
                ExpiredLogicalBytes = await expired.SelectMany(x => x.Versions).SumAsync(x => (long?)x.Size, cancellationToken) ?? 0,
                PendingVersions = await Db.ObjectVersions.IgnoreQueryFilters().CountAsync(x => x.PurgePendingUtc != null && !x.StoredObject!.IsProtected, cancellationToken),
                ReclaimedBytes = await Db.CleanupRuns.SumAsync(x => (long?)x.ReclaimedBytes, cancellationToken) ?? 0,
                UnresolvedFailures = await Db.CleanupFailures.CountAsync(cancellationToken),
                RepeatedFailures = await Db.CleanupFailures.CountAsync(x => x.ConsecutiveFailures >= recycle.Value.FailureAlertThreshold, cancellationToken),
                FailureAlertThreshold = recycle.Value.FailureAlertThreshold,
                CleanupIntervalMinutes = recycle.Value.CleanupIntervalMinutes,
                RetentionEnabled = retention.Value.Enabled,
                RecentDays = retention.Value.RecentDays,
                RecentLimit = retention.Value.MaxRecentVersions,
                OlderLimit = retention.Value.MaxOlderVersions,
                Runs = await Db.CleanupRuns.AsNoTracking().OrderByDescending(x => x.StartedUtc).Take(20).ToListAsync(cancellationToken),
                Failures = await Db.CleanupFailures.AsNoTracking().OrderByDescending(x => x.ConsecutiveFailures)
                    .ThenByDescending(x => x.LastFailedUtc).Take(50).ToListAsync(cancellationToken)
            }
        });
    }
}
