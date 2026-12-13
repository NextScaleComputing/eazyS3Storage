using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Areas.Bucket.Controllers;

public sealed partial class RecycleController
{
    [HttpPost("/Buckets/{id:guid}/Recycle/restore")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RestoreSelected(Guid id, Guid[] objectIds, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || objectIds.Length is < 1 or > 200)
            return BadRequest("Select between 1 and 200 files to restore.");
        if (!await Db.Buckets.AnyAsync(x => x.Id == id, cancellationToken)) return NotFound();
        var restored = 0;
        var failed = 0;
        foreach (var objectId in objectIds.Distinct())
        {
            try
            {
                if (await StorageService.RestoreAsync(id, objectId, cancellationToken)) restored++;
                else failed++;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                failed++;
                Db.ChangeTracker.Clear();
                logger.LogError(exception, "Bulk restore could not restore object {ObjectId} in bucket {BucketId}.", objectId, id);
            }
        }
        if (restored > 0) TempData["RecycleSuccess"] = $"Restored {restored} files and their retained versions.";
        if (failed > 0) TempData["RecycleError"] = $"{failed} selected files could not be restored. They may be unavailable or no longer recycled. Check the service logs for storage errors.";
        return RedirectToAction(nameof(Index), new { id });
    }
}
