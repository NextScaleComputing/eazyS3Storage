using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Authentication;
using EazyStorage.Service.Core.Models;
using EazyStorage.Service.ViewModels.Dashboard;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EazyStorage.Service.Areas.Bucket.Controllers;

public partial class ObjectController
{
    [Authorize(Roles = RoleNames.Admin)]
    [HttpPost("/Buckets/{id:guid}/objects/{objectId:guid}/protection")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateProtection(Guid id, Guid objectId, UpdateObjectProtectionViewModel model, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || !model.IsProtected.HasValue || string.IsNullOrWhiteSpace(model.Reason))
            return BadRequest("A protection state and a reason of up to 512 characters are required.");
        try
        {
            if (!await StorageService.SetProtectionAsync(id, objectId, model.IsProtected.Value, model.Reason, cancellationToken))
                return NotFound();
            TempData["ObjectSuccess"] = model.IsProtected.Value ? "File protection enabled." : "File protection removed.";
        }
        catch (StorageProtectionConflictException exception)
        {
            TempData["ObjectError"] = exception.Message;
        }
        return RedirectToAction(nameof(ObjectDetails), new { id, objectId });
    }

    [Authorize(Roles = RoleNames.Admin)]
    [HttpPost("/Buckets/{id:guid}/objects/{objectId:guid}/lock")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateObjectLock(
        Guid id,
        Guid objectId,
        string mode,
        DateTime? retainUntilUtc,
        string reason,
        CancellationToken cancellationToken)
    {
        if (!Enum.TryParse<ObjectLockMode>(mode, ignoreCase: true, out var parsedMode) || string.IsNullOrWhiteSpace(reason))
        {
            TempData["ObjectError"] = "A valid lock mode (None, Governance, Compliance) and reason are required.";
            return RedirectToAction(nameof(ObjectDetails), new { id, objectId });
        }

        try
        {
            if (!await StorageService.SetObjectLockAsync(id, objectId, parsedMode, retainUntilUtc, reason, cancellationToken))
                return NotFound();
            TempData["ObjectSuccess"] = parsedMode == ObjectLockMode.None
                ? "WORM object lock cleared."
                : $"WORM {parsedMode} lock active until {retainUntilUtc:u}.";
        }
        catch (Exception exception) when (exception is StorageProtectionConflictException or ArgumentException)
        {
            TempData["ObjectError"] = exception.Message;
        }

        return RedirectToAction(nameof(ObjectDetails), new { id, objectId });
    }
}
