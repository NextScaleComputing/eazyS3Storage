using EazyStorage.Service.Areas.AdminAPI.Models;
using EazyStorage.Service.Authentication;
using EazyStorage.Service.Configuration;
using EazyStorage.Service.Controllers;
using EazyStorage.Service.Operations;
using EazyStorage.Service.Storage;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace EazyStorage.Service.Areas.AdminAPI.Controllers;

[ApiController]
[Area("AdminAPI")]
[Authorize(Policy = AdminApiAuthentication.Policy)]
[EnableRateLimiting(RateLimitPolicies.AdminApi)]
[Route("api/monitoring")]
public sealed class MonitoringController(
    SystemMonitoringService monitoringService,
    StorageCleanupRunner cleanupRunner) : BaseController
{
    [HttpGet("overview")]
    public async Task<ActionResult<SystemOverviewResponse>> GetOverview(CancellationToken cancellationToken) =>
        Ok(await monitoringService.GetOverviewAsync(cancellationToken));

    [HttpGet("health")]
    public async Task<ActionResult<SystemHealthResponse>> GetHealth(CancellationToken cancellationToken) =>
        Ok(await monitoringService.GetHealthAsync(cancellationToken));

    [HttpGet("disk")]
    public ActionResult<DiskSpaceApiResponse> GetDisk() =>
        Ok(monitoringService.GetDiskStatus());

    [HttpGet("storage")]
    public async Task<ActionResult<StorageBreakdownResponse>> GetStorage(CancellationToken cancellationToken) =>
        Ok(await monitoringService.GetStorageBreakdownAsync(cancellationToken));

    [HttpGet("cleanup")]
    public async Task<ActionResult<CleanupMonitoringApiResponse>> GetCleanup(CancellationToken cancellationToken) =>
        Ok(await monitoringService.GetCleanupStatusAsync(cancellationToken));

    [HttpPost("cleanup/run")]
    public async Task<ActionResult<CleanupRunApiResponse>> TriggerCleanup(CancellationToken cancellationToken)
    {
        var run = await cleanupRunner.RunAsync(cancellationToken);
        return Ok(SystemMonitoringService.ToCleanupRunResponse(run));
    }
}
