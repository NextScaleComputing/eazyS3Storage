using EazyStorage.Service.Authentication;
using EazyStorage.Service.Controllers;
using EazyStorage.Service.ViewModels.Dashboard;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Areas.Bucket.Controllers;

[Area("Bucket")]
[Authorize(Roles = RoleNames.Admin)]
public sealed partial class EditController : BaseController
{
    [HttpGet("/Buckets/{id:guid}/edit")]
    public async Task<IActionResult> Index(Guid id, CancellationToken cancellationToken)
    {
        var model = await LoadEditModelAsync(id, cancellationToken);
        if (model is null)
            return NotFound();

        return Request.Headers.Accept.Any(x => x?.Contains("text/html", StringComparison.OrdinalIgnoreCase) == true)
            ? PartialView("_EditDrawer", model)
            : View(model);
    }

    [HttpPost("/Buckets/{id:guid}/rename")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Rename(Guid id, RenameBucketViewModel model, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        var name = model.Name.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            ModelState.AddModelError(nameof(model.Name), "A bucket name is required.");
            return BadRequest(ModelState);
        }

        var bucket = await Db.Buckets.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (bucket is null)
            return NotFound();

        if (await Db.Buckets.AnyAsync(x => x.Id != id && x.Name == name, cancellationToken))
        {
            ModelState.AddModelError(nameof(model.Name), "That bucket name is already in use.");
            return BadRequest(ModelState);
        }

        bucket.Name = name;
        await Db.SaveChangesAsync(cancellationToken);

        return RedirectToAction("Index", "Home", new { id });
    }

    [HttpPost("/Buckets/{id:guid}/description")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateDescription(Guid id, UpdateBucketDescriptionViewModel model, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        var bucket = await Db.Buckets.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (bucket is null)
            return NotFound();

        bucket.Description = string.IsNullOrWhiteSpace(model.Description) ? null : model.Description.Trim();
        await Db.SaveChangesAsync(cancellationToken);

        return RedirectToAction("Index", "Home", new { id });
    }

    private async Task<BucketEditPageViewModel?> LoadEditModelAsync(Guid id, CancellationToken cancellationToken)
    {
        var bucket = await Db.Buckets
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (bucket is null)
            return null;

        return new BucketEditPageViewModel
        {
            Id = bucket.Id,
            Name = bucket.Name,
            Description = bucket.Description,
            QuotaBytes = bucket.QuotaBytes,
            UsedBytes = await Db.ObjectVersions.IgnoreQueryFilters().Where(x => x.StoredObject!.BucketId == id)
                .SumAsync(x => (long?)x.Size, cancellationToken) ?? 0
        };
    }
}
