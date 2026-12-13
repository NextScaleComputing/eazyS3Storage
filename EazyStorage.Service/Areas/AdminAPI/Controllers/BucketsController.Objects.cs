using EazyStorage.Service.Areas.AdminAPI.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Areas.AdminAPI.Controllers;

public sealed partial class BucketsController
{
    [HttpGet("{id:guid}/objects")]
    public async Task<ActionResult<BucketObjectPageResponse>> ListObjects(
        Guid id,
        [FromQuery] BucketObjectQueryRequest request,
        CancellationToken cancellationToken)
    {
        var bucket = await Db.Buckets.AsNoTracking()
            .Where(x => x.Id == id)
            .Select(x => new { x.Id, x.Name })
            .SingleOrDefaultAsync(cancellationToken);
        if (bucket is null) return NotFound();

        var query = Db.Objects.AsNoTracking().Where(x => x.BucketId == id);
        if (!string.IsNullOrWhiteSpace(request.Prefix))
            query = query.Where(x => x.Key.StartsWith(request.Prefix.Trim()));
        if (!string.IsNullOrWhiteSpace(request.Search))
            query = query.Where(x => x.Key.Contains(request.Search.Trim()));

        var totalCount = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderBy(x => x.Key)
            .Skip(request.Offset)
            .Take(request.Limit)
            .Select(x => new BucketObjectSummaryResponse(
                x.Id,
                x.BucketId,
                x.Key,
                x.CurrentVersion != null ? x.CurrentVersion.ContentType : null,
                x.CurrentVersion != null ? x.CurrentVersion.Size : 0,
                x.Versions.Count,
                x.IsProtected,
                x.LockMode.ToString(),
                x.RetainUntilUtc,
                x.CurrentVersion != null ? x.CurrentVersion.CreatedUtc : null))
            .ToListAsync(cancellationToken);

        return Ok(new BucketObjectPageResponse(bucket.Id, bucket.Name, totalCount, request.Limit, request.Offset, items));
    }

    [HttpGet("{id:guid}/recycle-bin")]
    public async Task<ActionResult<RecycledObjectPageResponse>> ListRecycledObjects(
        Guid id,
        [FromQuery] BucketObjectQueryRequest request,
        CancellationToken cancellationToken)
    {
        var bucket = await Db.Buckets.AsNoTracking()
            .Where(x => x.Id == id)
            .Select(x => new { x.Id, x.Name })
            .SingleOrDefaultAsync(cancellationToken);
        if (bucket is null) return NotFound();

        var query = Db.Objects.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.BucketId == id && x.DeletedUtc != null);
        if (!string.IsNullOrWhiteSpace(request.Prefix))
            query = query.Where(x => x.Key.StartsWith(request.Prefix.Trim()));
        if (!string.IsNullOrWhiteSpace(request.Search))
            query = query.Where(x => x.Key.Contains(request.Search.Trim()));

        var totalCount = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderByDescending(x => x.DeletedUtc)
            .Skip(request.Offset)
            .Take(request.Limit)
            .Select(x => new RecycledObjectSummaryResponse(
                x.Id,
                x.BucketId,
                x.Key,
                x.Versions.Sum(v => (long?)v.Size) ?? 0,
                x.Versions.Count,
                x.IsProtected,
                x.LockMode.ToString(),
                x.RetainUntilUtc,
                x.DeletedUtc!.Value))
            .ToListAsync(cancellationToken);

        return Ok(new RecycledObjectPageResponse(bucket.Id, bucket.Name, totalCount, request.Limit, request.Offset, items));
    }

    [HttpPost("{id:guid}/recycle-bin/{objectId:guid}/restore")]
    public async Task<IActionResult> RestoreRecycledObject(Guid id, Guid objectId, CancellationToken cancellationToken)
    {
        if (!await Db.Buckets.AnyAsync(x => x.Id == id, cancellationToken))
            return NotFound();

        var restored = await StorageService.RestoreAsync(id, objectId, cancellationToken);
        return restored ? NoContent() : NotFound();
    }
}
