using EazyStorage.Service.Authentication;
using EazyStorage.Service.Configuration;
using EazyStorage.Service.Controllers;
using EazyStorage.Service.ViewModels.Dashboard;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace EazyStorage.Service.Areas.Bucket.Controllers;

[Area("Bucket")]
[Authorize(Roles = RoleNames.AdminOrOperator)]
public sealed partial class RecycleController(
    IOptions<RecycleBinOptions> options,
    ILogger<RecycleController> logger) : BaseController
{
    [HttpGet("/Buckets/{id:guid}/Recycle")]
    public async Task<IActionResult> Index(Guid id, CancellationToken cancellationToken, string? search = null, int page = 1,
        DateTime? deletedFromUtc = null, DateTime? deletedToUtc = null, Guid? folderId = null)
    {
        if (!ModelState.IsValid || (deletedFromUtc.HasValue && deletedToUtc.HasValue && deletedFromUtc.Value.Date > deletedToUtc.Value.Date))
            return BadRequest("Enter a valid deletion date range (UTC).");
        const int pageSize = 50;
        var bucket = await Db.Buckets.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (bucket is null) return NotFound();

        var folder = folderId.HasValue
            ? await Db.ObjectFolders.AsNoTracking().SingleOrDefaultAsync(x => x.Id == folderId && x.BucketId == id, cancellationToken)
            : null;
        if (folderId.HasValue && folder is null) return NotFound();

        search = search?.Trim();
        var query = Db.Objects.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.BucketId == id && x.DeletedUtc != null);
        var totalRetainedBytes = await query.SelectMany(x => x.Versions).SumAsync(x => (long?)x.Size, cancellationToken) ?? 0;
        if (folder is not null)
            query = query.Where(x => x.Key.StartsWith(folder.Path + "/"));
        if (deletedFromUtc.HasValue)
            query = query.Where(x => x.DeletedUtc >= deletedFromUtc.Value.Date);
        if (deletedToUtc.HasValue)
            query = query.Where(x => x.DeletedUtc!.Value.Date <= deletedToUtc.Value.Date);
        if (!string.IsNullOrWhiteSpace(search))
        {
            query = query.Where(x => x.Key.Contains(search) || (x.ShortName != null && x.ShortName.Contains(search)));
        }

        var totalItems = await query.CountAsync(cancellationToken);
        page = Math.Clamp(page, 1, Math.Max(1, (int)Math.Ceiling(totalItems / (double)pageSize)));
        var objects = await query.OrderByDescending(x => x.DeletedUtc).ThenBy(x => x.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(x => new RecycledObjectViewModel
            {
                Id = x.Id,
                Key = x.Key,
                ShortName = x.ShortName,
                DeletedUtc = x.DeletedUtc!.Value,
                VersionCount = x.Versions.Count,
                TotalSize = x.Versions.Sum(version => (long?)version.Size) ?? 0
            }).ToListAsync(cancellationToken);

        return View(new BucketRecycleViewModel
        {
            BucketId = id,
            BucketName = bucket.Name,
            RetentionDays = options.Value.RetentionDays,
            CleanupIntervalMinutes = options.Value.CleanupIntervalMinutes,
            Search = search,
            FolderId = folderId,
            FolderPath = folder?.Path,
            DeletedFromUtc = deletedFromUtc,
            DeletedToUtc = deletedToUtc,
            TotalRetainedBytes = totalRetainedBytes,
            FilteredRetainedBytes = await query.SelectMany(x => x.Versions).SumAsync(x => (long?)x.Size, cancellationToken) ?? 0,
            Page = page,
            PageSize = pageSize,
            TotalItems = totalItems,
            Objects = objects
        });
    }

    [HttpPost("/Buckets/{id:guid}/Recycle/{objectId:guid}/restore")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Restore(Guid id, Guid objectId, CancellationToken cancellationToken)
    {
        if (!await Db.Buckets.AnyAsync(x => x.Id == id, cancellationToken)) return NotFound();

        try
        {
            if (await StorageService.RestoreAsync(id, objectId, cancellationToken))
            {
                TempData["RecycleSuccess"] = "File and all its versions restored.";
            }
            else
            {
                TempData["RecycleError"] = "The file could not be restored. It may already be restored, permanently removed, or have missing version data.";
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            logger.LogError(exception, "Could not restore recycled object {ObjectId} in bucket {BucketId}.", objectId, id);
            TempData["RecycleError"] = "The file could not be restored because its stored data could not be accessed. Check the service logs and try again.";
        }

        return RedirectToAction(nameof(Index), new { id });
    }
}
