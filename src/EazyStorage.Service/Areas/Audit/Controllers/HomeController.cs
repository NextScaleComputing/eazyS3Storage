using EazyStorage.Service.Authentication;
using EazyStorage.Service.Controllers;
using EazyStorage.Service.ViewModels.Audit;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Areas.Audit.Controllers;

[Area("Audit")]
[Authorize(Roles = RoleNames.Admin)]
[Route("/{Area}/{Controller=Home}/{action=Index}")]
public sealed class HomeController : BaseController
{
    [HttpGet]
    public async Task<IActionResult> Index(
        [FromQuery] string? action,
        string? actor,
        string? correlationId,
        Guid? bucketId,
        DateTime? fromUtc,
        DateTime? toUtc,
        CancellationToken cancellationToken)
    {
        var query = Db.AuditLogs.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(action))
            query = query.Where(entry => entry.Action == action.Trim());
        if (!string.IsNullOrWhiteSpace(actor))
            query = query.Where(entry => entry.Actor == actor.Trim());
        if (!string.IsNullOrWhiteSpace(correlationId))
            query = query.Where(entry => entry.CorrelationId == correlationId.Trim());
        if (bucketId is not null)
            query = query.Where(entry => entry.BucketId == bucketId);
        if (fromUtc is not null)
            query = query.Where(entry => entry.OccurredUtc >= fromUtc.Value.ToUniversalTime());
        if (toUtc is not null)
            query = query.Where(entry => entry.OccurredUtc <= toUtc.Value.ToUniversalTime());

        var entries = await query
            .OrderByDescending(entry => entry.OccurredUtc)
            .Take(200)
            .Select(entry => new AuditLogListItemViewModel
            {
                OccurredUtc = entry.OccurredUtc,
                Action = entry.Action,
                Actor = entry.Actor,
                CorrelationId = entry.CorrelationId,
                BucketId = entry.BucketId,
                ObjectId = entry.ObjectId,
                ObjectVersionId = entry.ObjectVersionId,
                ClientIpAddress = entry.ClientIpAddress,
                Details = entry.Details
            })
            .ToListAsync(cancellationToken);

        return View(new AuditLogIndexViewModel
        {
            Action = action,
            Actor = actor,
            CorrelationId = correlationId,
            BucketId = bucketId,
            FromUtc = fromUtc,
            ToUtc = toUtc,
            Entries = entries
        });
    }
}
