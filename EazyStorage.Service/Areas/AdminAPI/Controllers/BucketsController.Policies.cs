using System.ComponentModel.DataAnnotations;
using EazyStorage.Service.Areas.S3API;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Areas.AdminAPI.Controllers;

public sealed class UpdateBucketLifecycleRequest
{
    [Range(1, 36_500)]
    public int? ObjectExpirationDays { get; set; }

    [Range(1, 36_500)]
    public int? RecycleRetentionDaysOverride { get; set; }

    [Range(1, 10_000)]
    public int? MaxRecentVersionsOverride { get; set; }

    [Range(1, 10_000)]
    public int? MaxOlderVersionsOverride { get; set; }
}

public sealed record BucketLifecycleResponse(
    Guid BucketId,
    string BucketName,
    int? ObjectExpirationDays,
    int? RecycleRetentionDaysOverride,
    int? MaxRecentVersionsOverride,
    int? MaxOlderVersionsOverride);

public sealed class UpdateBucketCorsRequest
{
    public List<BucketCorsRule> Rules { get; set; } = [];
}

public sealed partial class BucketsController
{
    [HttpGet("{id:guid}/lifecycle")]
    public async Task<ActionResult<BucketLifecycleResponse>> GetLifecycle(Guid id, CancellationToken cancellationToken)
    {
        var bucket = await Db.Buckets.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (bucket is null) return NotFound();
        return Ok(new BucketLifecycleResponse(
            bucket.Id,
            bucket.Name,
            bucket.ObjectExpirationDays,
            bucket.RecycleRetentionDaysOverride,
            bucket.MaxRecentVersionsOverride,
            bucket.MaxOlderVersionsOverride));
    }

    [HttpPut("{id:guid}/lifecycle")]
    public async Task<ActionResult<BucketLifecycleResponse>> UpdateLifecycle(
        Guid id,
        UpdateBucketLifecycleRequest request,
        CancellationToken cancellationToken)
    {
        using var mutation = await mutationLock.AcquireAsync(id, cancellationToken);
        var bucket = await Db.Buckets.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (bucket is null) return NotFound();

        bucket.ObjectExpirationDays = request.ObjectExpirationDays;
        bucket.RecycleRetentionDaysOverride = request.RecycleRetentionDaysOverride;
        bucket.MaxRecentVersionsOverride = request.MaxRecentVersionsOverride;
        bucket.MaxOlderVersionsOverride = request.MaxOlderVersionsOverride;
        await Db.SaveChangesAsync(cancellationToken);

        await AuditLogs.WriteAsync(
            "BucketLifecycleUpdated",
            bucketId: id,
            details: $"ExpirationDays={bucket.ObjectExpirationDays?.ToString() ?? "None"}; RecycleDays={bucket.RecycleRetentionDaysOverride?.ToString() ?? "Default"}; MaxRecent={bucket.MaxRecentVersionsOverride?.ToString() ?? "Default"}; MaxOlder={bucket.MaxOlderVersionsOverride?.ToString() ?? "Default"}",
            cancellationToken: cancellationToken);

        return Ok(new BucketLifecycleResponse(
            bucket.Id,
            bucket.Name,
            bucket.ObjectExpirationDays,
            bucket.RecycleRetentionDaysOverride,
            bucket.MaxRecentVersionsOverride,
            bucket.MaxOlderVersionsOverride));
    }

    [HttpGet("{id:guid}/cors")]
    public async Task<ActionResult<IReadOnlyList<BucketCorsRule>>> GetCors(Guid id, CancellationToken cancellationToken)
    {
        var bucket = await Db.Buckets.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (bucket is null) return NotFound();
        return Ok(BucketCorsEvaluator.Parse(bucket.CorsRulesJson));
    }

    [HttpPut("{id:guid}/cors")]
    public async Task<ActionResult<IReadOnlyList<BucketCorsRule>>> UpdateCors(
        Guid id,
        UpdateBucketCorsRequest request,
        CancellationToken cancellationToken)
    {
        var serialized = BucketCorsEvaluator.SerializeAndValidate(request.Rules, out var error);
        if (error is not null) return BadRequest(error);

        using var mutation = await mutationLock.AcquireAsync(id, cancellationToken);
        var bucket = await Db.Buckets.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (bucket is null) return NotFound();

        bucket.CorsRulesJson = serialized;
        await Db.SaveChangesAsync(cancellationToken);

        await AuditLogs.WriteAsync(
            "BucketCorsUpdated",
            bucketId: id,
            details: $"RulesCount={request.Rules.Count}",
            cancellationToken: cancellationToken);

        return Ok(BucketCorsEvaluator.Parse(bucket.CorsRulesJson));
    }
}
