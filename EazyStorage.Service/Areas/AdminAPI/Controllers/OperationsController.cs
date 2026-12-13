using EazyStorage.Service.Authentication;
using EazyStorage.Service.Configuration;
using EazyStorage.Service.Controllers;
using EazyStorage.Service.Operations;
using EazyStorage.Service.Storage;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Areas.AdminAPI.Controllers;

[ApiController]
[Area("AdminAPI")]
[Authorize(Policy = AdminApiAuthentication.Policy)]
[EnableRateLimiting(RateLimitPolicies.AdminApi)]
[Route("api/operations")]
public sealed class OperationsController(
    DisasterRecoveryService drService,
    IntegrityScrubberRunner scrubberRunner) : BaseController
{
    [HttpGet("dr/readiness")]
    public async Task<ActionResult<DrReadinessReport>> GetDrReadiness(CancellationToken cancellationToken) =>
        Ok(await drService.GetReadinessAsync(cancellationToken));

    [HttpGet("dr/manifest")]
    public async Task<ActionResult<DrManifestExport>> ExportDrManifest(CancellationToken cancellationToken) =>
        Ok(await drService.ExportManifestAsync(cancellationToken));

    [HttpGet("scrub")]
    public async Task<IActionResult> GetScrubStatus(CancellationToken cancellationToken)
    {
        var runs = await Db.IntegrityScrubRuns.AsNoTracking()
            .OrderByDescending(x => x.StartedUtc)
            .Take(20)
            .Select(x => new { x.Id, x.StartedUtc, x.CompletedUtc, x.BlobsChecked, x.IssuesFound, x.BytesVerified, x.Status, x.ErrorMessage })
            .ToListAsync(cancellationToken);

        var issues = await Db.IntegrityScrubIssues.AsNoTracking()
            .Where(x => x.ResolvedUtc == null)
            .OrderByDescending(x => x.DetectedUtc)
            .Take(100)
            .Select(x => new { x.Id, x.BucketId, x.ObjectVersionId, x.PhysicalPath, x.ExpectedBlobHash, x.ActualBlobHash, x.IssueType, x.Details, x.DetectedUtc })
            .ToListAsync(cancellationToken);

        return Ok(new { runs, unresolvedIssues = issues });
    }

    [HttpPost("scrub")]
    public async Task<IActionResult> TriggerScrub(CancellationToken cancellationToken)
    {
        var run = await scrubberRunner.RunAsync(cancellationToken);
        return Ok(new { run.Id, run.StartedUtc, run.CompletedUtc, run.BlobsChecked, run.IssuesFound, run.BytesVerified, run.Status, run.ErrorMessage });
    }
}
