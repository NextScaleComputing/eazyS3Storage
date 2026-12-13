using EazyStorage.Infrastructure.Entities;
using BucketEntity = EazyStorage.Infrastructure.Entities.Bucket;
using EazyStorage.Service.Areas.AdminAPI.Models;
using EazyStorage.Service.Authentication;
using EazyStorage.Service.Configuration;
using EazyStorage.Service.Controllers;
using EazyStorage.Service.Core.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Areas.AdminAPI.Controllers;

[ApiController]
[Area("AdminAPI")]
[Authorize(Policy = AdminApiAuthentication.Policy)]
[EnableRateLimiting(RateLimitPolicies.AdminApi)]
[Route("api/buckets")]
public sealed partial class BucketsController(StorageMutationLock mutationLock) : BaseController
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<BucketResponse>>> List(CancellationToken cancellationToken)
    {
        var buckets = await Db.Buckets
            .AsNoTracking()
            .OrderBy(x => x.Name)
            .ToListAsync(cancellationToken);

        return Ok(buckets.Select(ToResponse).ToList());
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<BucketResponse>> Get(Guid id, CancellationToken cancellationToken)
    {
        var bucket = await Db.Buckets
            .AsNoTracking()
            .Where(x => x.Id == id)
            .SingleOrDefaultAsync(cancellationToken);

        return bucket is null ? NotFound() : Ok(ToResponse(bucket));
    }

    [HttpPost]
    public async Task<ActionResult<BucketResponse>> Create(
        CreateBucketRequest request,
        CancellationToken cancellationToken)
    {
        var name = request.Name.Trim();
        if (name.Length == 0)
            return BadRequest("Bucket name is required.");

        if (await Db.Buckets.AnyAsync(x => x.Name == name, cancellationToken))
            return Conflict("That bucket name is already in use.");

        long? quota;
        try { quota = Core.Models.BucketQuota.Resolve(request.QuotaGB); }
        catch (ArgumentException exception) { return BadRequest(exception.Message); }
        var bucket = new BucketEntity { Id = Guid.NewGuid(), Name = name, QuotaBytes = quota };
        Db.Buckets.Add(bucket);
        await Db.SaveChangesAsync(cancellationToken);

        return CreatedAtAction(nameof(Get), new { id = bucket.Id }, ToResponse(bucket));
    }

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<BucketResponse>> Update(
        Guid id,
        UpdateBucketRequest request,
        CancellationToken cancellationToken)
    {
        var bucket = await Db.Buckets.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (bucket is null)
            return NotFound();

        var name = request.Name.Trim();
        if (name.Length == 0)
            return BadRequest("Bucket name is required.");

        if (await Db.Buckets.AnyAsync(x => x.Id != id && x.Name == name, cancellationToken))
            return Conflict("That bucket name is already in use.");

        bucket.Name = name;
        await Db.SaveChangesAsync(cancellationToken);
        return Ok(ToResponse(bucket));
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        using var mutation = await mutationLock.AcquireAsync(cancellationToken);
        var bucket = await Db.Buckets.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (bucket is null)
            return NotFound();

        if (await Db.Objects.IgnoreQueryFilters().AnyAsync(x => x.BucketId == id, cancellationToken))
            return Conflict("Bucket is not empty. Recycled files must finish permanent cleanup before the bucket can be deleted.");

        Db.Buckets.Remove(bucket);
        await Db.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    private static BucketResponse ToResponse(BucketEntity bucket) =>
        new(bucket.Id, bucket.Name, bucket.CreatedUtc, bucket.Objects.Count, bucket.QuotaBytes, bucket.UsedBytes);

    [HttpPut("{id:guid}/quota")]
    public async Task<IActionResult> UpdateQuota(Guid id, UpdateBucketQuotaRequest request, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid) return BadRequest(ModelState);
        long? quota;
        try { quota = Core.Models.BucketQuota.Resolve(request.QuotaGB); }
        catch (ArgumentException exception) { return BadRequest(exception.Message); }
        using var mutation = await mutationLock.AcquireAsync(cancellationToken);
        var bucket = await Db.Buckets.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (bucket is null) return NotFound();
        bucket.QuotaBytes = quota;
        await Db.SaveChangesAsync(cancellationToken);
        await AuditLogs.WriteAsync("BucketQuotaChanged", bucketId: id,
            details: $"QuotaBytes={quota?.ToString() ?? "Unlimited"}", cancellationToken: cancellationToken);
        return Ok(ToResponse(bucket));
    }
}
