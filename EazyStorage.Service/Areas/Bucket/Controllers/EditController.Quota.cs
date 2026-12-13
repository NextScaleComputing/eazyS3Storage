using EazyStorage.Service.Core.Services;
using EazyStorage.Service.ViewModels.Dashboard;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Areas.Bucket.Controllers;

public sealed partial class EditController
{
    [HttpPost("/Buckets/{id:guid}/quota")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateQuota(Guid id, UpdateBucketQuotaViewModel model, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid) return BadRequest(ModelState);
        long? quota;
        try { quota = Core.Models.BucketQuota.Resolve(model.QuotaGB, model.QuotaBytes); }
        catch (ArgumentException exception) { return BadRequest(exception.Message); }
        using var mutation = await HttpContext.RequestServices.GetRequiredService<StorageMutationLock>().AcquireAsync(cancellationToken);
        var bucket = await Db.Buckets.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (bucket is null) return NotFound();
        bucket.QuotaBytes = quota;
        await Db.SaveChangesAsync(cancellationToken);
        await AuditLogs.WriteAsync("BucketQuotaChanged", bucketId: id,
            details: $"QuotaBytes={quota?.ToString() ?? "Unlimited"}", cancellationToken: cancellationToken);
        return RedirectToAction("Index", "Home", new { id });
    }
}
