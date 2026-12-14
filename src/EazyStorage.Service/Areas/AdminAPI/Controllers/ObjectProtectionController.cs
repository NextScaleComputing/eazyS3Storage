using System.ComponentModel.DataAnnotations;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Authentication;
using EazyStorage.Service.Configuration;
using EazyStorage.Service.Controllers;
using EazyStorage.Service.Core.Models;
using EazyStorage.Service.ViewModels.Dashboard;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Areas.AdminAPI.Controllers;

public sealed class UpdateObjectLockRequest
{
    [Required]
    public string Mode { get; set; } = nameof(ObjectLockMode.None);

    public DateTime? RetainUntilUtc { get; set; }

    [Required, StringLength(512, MinimumLength = 1)]
    public string Reason { get; set; } = string.Empty;
}

[ApiController]
[Area("AdminAPI")]
[Authorize(Policy = AdminApiAuthentication.Policy)]
[EnableRateLimiting(RateLimitPolicies.AdminApi)]
[Route("api/buckets/{bucketId:guid}/objects/{objectId:guid}/protection")]
public sealed class ObjectProtectionController : BaseController
{
    [HttpGet]
    public async Task<IActionResult> Get(Guid bucketId, Guid objectId, CancellationToken cancellationToken)
    {
        var protection = await Db.Objects.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.Id == objectId && x.BucketId == bucketId)
            .Select(x => new
            {
                x.Id,
                x.BucketId,
                x.Key,
                x.IsProtected,
                LockMode = x.LockMode.ToString(),
                x.RetainUntilUtc,
                x.ProtectionChangedUtc,
                x.ProtectionChangedBy,
                x.ProtectionReason
            })
            .SingleOrDefaultAsync(cancellationToken);
        return protection is null ? NotFound() : Ok(protection);
    }

    [HttpPut]
    public async Task<IActionResult> Update(Guid bucketId, Guid objectId, UpdateObjectProtectionViewModel request, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || !request.IsProtected.HasValue) return BadRequest(ModelState);
        try
        {
            if (!await StorageService.SetProtectionAsync(bucketId, objectId, request.IsProtected.Value, request.Reason, cancellationToken))
                return NotFound();
            return await Get(bucketId, objectId, cancellationToken);
        }
        catch (ArgumentException exception) { return BadRequest(exception.Message); }
        catch (StorageProtectionConflictException exception) { return Conflict(exception.Message); }
    }

    [HttpPut("lock")]
    public async Task<IActionResult> UpdateLock(Guid bucketId, Guid objectId, UpdateObjectLockRequest request, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid) return BadRequest(ModelState);
        if (!Enum.TryParse<ObjectLockMode>(request.Mode?.Trim(), ignoreCase: true, out var mode) || !Enum.IsDefined(mode))
            return BadRequest("Mode must be None, Governance, or Compliance.");

        try
        {
            if (!await StorageService.SetObjectLockAsync(bucketId, objectId, mode, request.RetainUntilUtc, request.Reason, cancellationToken))
                return NotFound();
            return await Get(bucketId, objectId, cancellationToken);
        }
        catch (ArgumentException exception) { return BadRequest(exception.Message); }
        catch (StorageProtectionConflictException exception) { return Conflict(exception.Message); }
    }
}
