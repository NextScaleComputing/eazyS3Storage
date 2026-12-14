using EazyStorage.Service.Areas.AdminAPI.Models;
using EazyStorage.Service.Authentication;
using EazyStorage.Service.Configuration;
using EazyStorage.Service.Controllers;
using EazyStorage.Service.Operations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace EazyStorage.Service.Areas.AdminAPI.Controllers;

[ApiController]
[Area("AdminAPI")]
[Authorize(Policy = AdminApiAuthentication.Policy)]
[EnableRateLimiting(RateLimitPolicies.AdminApi)]
[Route("api/audit")]
public sealed class AuditController(SystemMonitoringService monitoringService) : BaseController
{
    [HttpGet]
    public async Task<ActionResult<AuditLogPageResponse>> List(
        [FromQuery] AuditLogQueryRequest request,
        CancellationToken cancellationToken) =>
        Ok(await monitoringService.QueryAuditLogsAsync(request, cancellationToken));
}
