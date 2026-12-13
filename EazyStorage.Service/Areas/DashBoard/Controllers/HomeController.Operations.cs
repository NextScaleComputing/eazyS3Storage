using System.Text.Json;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Authentication;
using EazyStorage.Service.Operations;
using EazyStorage.Service.Storage;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Areas.DashBoard.Controllers;

public sealed record OperationsViewModel(
    DrReadinessReport Readiness,
    IReadOnlyList<IntegrityScrubRun> RecentRuns,
    IReadOnlyList<IntegrityScrubIssue> UnresolvedIssues);

public partial class HomeController
{
    [Authorize(Roles = RoleNames.Admin)]
    [HttpGet("/Dashboard/Operations")]
    public async Task<IActionResult> Operations(
        [FromServices] DisasterRecoveryService drService,
        CancellationToken cancellationToken)
    {
        var readiness = await drService.GetReadinessAsync(cancellationToken);
        var runs = await Db.IntegrityScrubRuns.AsNoTracking()
            .OrderByDescending(x => x.StartedUtc)
            .Take(15)
            .ToListAsync(cancellationToken);
        var issues = await Db.IntegrityScrubIssues.AsNoTracking()
            .Where(x => x.ResolvedUtc == null)
            .OrderByDescending(x => x.DetectedUtc)
            .Take(50)
            .ToListAsync(cancellationToken);

        return View("Operations", new OperationsViewModel(readiness, runs, issues));
    }

    [Authorize(Roles = RoleNames.Admin)]
    [HttpPost("/Dashboard/Operations/Scrub")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> TriggerScrub(
        [FromServices] IntegrityScrubberRunner scrubber,
        CancellationToken cancellationToken)
    {
        var run = await scrubber.RunAsync(cancellationToken);
        TempData[run.IssuesFound == 0 ? "OpsSuccess" : "OpsError"] =
            $"Integrity scrub finished ({run.Status}): verified {run.BlobsChecked} blob(s) ({run.BytesVerified:N0} bytes), found {run.IssuesFound} issue(s).";
        return RedirectToAction(nameof(Operations));
    }

    [Authorize(Roles = RoleNames.Admin)]
    [HttpGet("/Dashboard/Operations/Manifest")]
    public async Task<IActionResult> DownloadDrManifest(
        [FromServices] DisasterRecoveryService drService,
        CancellationToken cancellationToken)
    {
        var manifest = await drService.ExportManifestAsync(cancellationToken);
        var json = JsonSerializer.SerializeToUtf8Bytes(manifest, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
        return File(json, "application/json", $"eazystorage-dr-manifest-{DateTime.UtcNow:yyyyMMddTHHmmssZ}.json");
    }
}
