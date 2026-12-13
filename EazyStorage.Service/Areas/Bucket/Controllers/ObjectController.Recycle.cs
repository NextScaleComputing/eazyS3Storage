using EazyStorage.Service.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Areas.Bucket.Controllers;

public partial class ObjectController
{
    [Authorize(Roles = RoleNames.AdminOrOperator)]
    [HttpPost("/Buckets/{id:guid}/objects/{objectId:guid}/delete")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(Guid id, Guid objectId, CancellationToken cancellationToken, string? returnUrl = null)
    {
        var storedObject = await Db.Objects.AsNoTracking()
            .Where(x => x.Id == objectId && x.BucketId == id)
            .Select(x => new { x.Key, BucketName = x.Bucket!.Name })
            .SingleOrDefaultAsync(cancellationToken);
        if (storedObject is null) return NotFound();

        try
        {
            if (await StorageService.DeleteAsync(storedObject.BucketName, storedObject.Key, cancellationToken))
                TempData["RecycleSuccess"] = "File moved to the recycle bin. You can restore it before permanent cleanup.";
        }
        catch (Core.Models.StorageObjectProtectedException exception)
        {
            TempData["ObjectError"] = exception.Message;
            if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
                return LocalRedirect(returnUrl);
            return RedirectToAction(nameof(ObjectDetails), new { id, objectId });
        }

        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
            return LocalRedirect(returnUrl);
        return RedirectToAction(nameof(RecycleController.Index), "Recycle", new { id });
    }
}
