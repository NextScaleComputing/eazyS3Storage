using EazyStorage.Service.Authentication;
using EazyStorage.Service.ViewModels.Dashboard;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace EazyStorage.Service.Areas.DashBoard.ViewComponents;

public class DashboardMenuViewComponent(
    EazyStorage.Infrastructure.Data.StorageDbContext db,
    IMemoryCache? cache = null) : ViewComponent
{
    private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(5);

    public async Task<IViewComponentResult> InvokeAsync(CancellationToken cancellationToken = default)
    {
        var isAdmin = HttpContext.User.IsInRole(RoleNames.Admin);
        var model = await LoadMenuCountsAsync(isAdmin, cancellationToken);
        return View("~/Areas/DashBoard/Views/Shared/Components/DashboardMenu/Default.cshtml", model);
    }

    private async Task<DashboardViewModel> LoadMenuCountsAsync(bool isAdmin, CancellationToken cancellationToken)
    {
        var cacheKey = isAdmin ? "DashboardMenu:Counts:Admin" : "DashboardMenu:Counts:User";
        if (cache is not null && cache.TryGetValue(cacheKey, out DashboardViewModel? cached) && cached is not null)
            return cached;

        var model = new DashboardViewModel
        {
            BucketCount = await db.Buckets.CountAsync(cancellationToken),
            ApiKeyCount = isAdmin ? await db.ApiKeys.CountAsync(x => x.RevokedUtc == null, cancellationToken) : 0,
            UserCount = isAdmin ? await db.Users.CountAsync(cancellationToken) : 0,
            ClusterNodeCount = isAdmin ? await db.ClusterNodes.CountAsync(cancellationToken) : 0
        };

        cache?.Set(cacheKey, model, CacheDuration);
        return model;
    }
}
