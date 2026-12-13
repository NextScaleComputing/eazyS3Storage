using EazyStorage.Service.Authentication;
using EazyStorage.Service.Controllers;
using EazyStorage.Service.Core.Interfaces;
using EazyStorage.Service.ViewModels.Dashboard;
using EazyStorage.Infrastructure.Entities;
using BucketEntity = EazyStorage.Infrastructure.Entities.Bucket;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Areas.Buckets.Controllers;

[Area("Buckets")]
[Authorize]
[Route("/{Area}/{Controller=Home}/{action=Index}")]
public partial class HomeController() : BaseController
{
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        var buckets = await Db.Buckets
            .AsNoTracking()
            .OrderBy(x => x.Name)
            .Select(x => new BucketListItemViewModel
            {
                Id = x.Id,
                Name = x.Name,
                QuotaBytes = x.QuotaBytes,
                UsedBytes = x.UsedBytes,
                CreatedUtc = x.CreatedUtc,
                ObjectCount = x.Objects.Count
            })
            .ToListAsync(cancellationToken);

        return View(buckets);
    }

    [Authorize(Roles = RoleNames.Admin)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(CreateBucketViewModel model, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid) return View(nameof(Index), await LoadBucketsAsync(cancellationToken));
        model.Name = model.Name.Trim();
        model.Description = string.IsNullOrWhiteSpace(model.Description) ? null : model.Description.Trim();
        if (await Db.Buckets.AnyAsync(x => x.Name == model.Name, cancellationToken))
        {
            ModelState.AddModelError(nameof(model.Name), "That bucket name is already in use.");
            return View(nameof(Index),await LoadBucketsAsync(cancellationToken));
        }

        long? quota;
        try { quota = EazyStorage.Service.Core.Models.BucketQuota.Resolve(model.QuotaGB); }
        catch (ArgumentException exception)
        {
            ModelState.AddModelError(nameof(model.QuotaGB), exception.Message);
            return View(nameof(Index), await LoadBucketsAsync(cancellationToken));
        }

        Db.Buckets.Add(new BucketEntity { Id = Guid.NewGuid(), Name = model.Name, Description = model.Description, QuotaBytes = quota });
        await Db.SaveChangesAsync(cancellationToken);

        return RedirectToAction(nameof(Index));
    }

    [Authorize(Roles = RoleNames.Admin)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        using var mutation = await HttpContext.RequestServices.GetRequiredService<EazyStorage.Service.Core.Services.StorageMutationLock>().AcquireAsync(cancellationToken);
        var bucket = await Db.Buckets.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (bucket is null) return NotFound();

        if (await Db.Objects.IgnoreQueryFilters().AnyAsync(x => x.BucketId == id, cancellationToken))
        {
            TempData["BucketDeleteError"] = "Bucket is not empty. Recycled files must finish permanent cleanup first.";
            return RedirectToAction(nameof(Index));
        }

        Db.Buckets.Remove(bucket);
        await Db.SaveChangesAsync(cancellationToken);

        return RedirectToAction(nameof(Index));
    }

    private async Task<IReadOnlyList<BucketListItemViewModel>> LoadBucketsAsync(CancellationToken cancellationToken) =>
        await Db.Buckets.AsNoTracking().OrderBy(x => x.Name).Select(x => new BucketListItemViewModel
        {
            Id = x.Id,
            Name = x.Name,
            QuotaBytes = x.QuotaBytes,
            UsedBytes = x.UsedBytes,
            CreatedUtc = x.CreatedUtc,
            ObjectCount = x.Objects.Count
        }).ToListAsync(cancellationToken);

}