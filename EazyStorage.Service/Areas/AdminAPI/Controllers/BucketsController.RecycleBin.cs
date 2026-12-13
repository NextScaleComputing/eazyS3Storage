using EazyStorage.Infrastructure.Helper;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Areas.AdminAPI.Controllers;

public sealed partial class BucketsController
{
    // A non-destructive, authenticated capability probe; no bucket lookup or mutation is needed.
    [HttpOptions("{id:guid}/recycle-bin")]
    public IActionResult RecycleBinCapabilities()
    {
        Response.Headers.Allow = "GET, DELETE, OPTIONS";
        return NoContent();
    }

    /// <summary>
    /// Permanently removes one recycled object and all its versions without waiting for retention expiry.
    /// Protected and active objects cannot be purged. An already absent object is a successful no-op.
    /// </summary>
    [HttpDelete("{id:guid}/recycle-bin")]
    public async Task<IActionResult> PurgeRecycledObject(Guid id, [FromQuery] string key, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(key))
            return BadRequest("An exact object key is required. This endpoint does not empty the entire recycle bin.");
        if (!await Db.Buckets.AnyAsync(x => x.Id == id, cancellationToken))
            return NotFound();

        var keyHash = ObjectHash.ComputeNormalized(key);
        var file = await Db.Objects.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.BucketId == id && x.KeyHash == keyHash, cancellationToken);
        if (file is null)
            return NoContent();
        if (file.DeletedUtc is null)
            return Conflict("The object must be moved to the recycle bin before permanent deletion.");
        if (file.IsProtected)
            return Conflict("Protected objects cannot be permanently deleted. Remove protection first.");

        // The storage service acquires the mutation lock, rechecks state/protection,
        // preserves shared blobs, removes retained versions, and writes the purge audit.
        var result = await StorageService.PurgeWithResultAsync(file.Id, DateTime.UtcNow, cancellationToken);
        if (result.ObjectsRemoved == 0 && await Db.Objects.IgnoreQueryFilters().AnyAsync(x => x.Id == file.Id, cancellationToken))
            return Conflict("The object could not be permanently deleted. It may have been restored or protected; retry after checking its state.");

        return NoContent();
    }
}
