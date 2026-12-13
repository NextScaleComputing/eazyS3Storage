using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Authentication;
using EazyStorage.Service.Cluster;
using EazyStorage.Service.Configuration;
using EazyStorage.Service.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace EazyStorage.Service.Areas.AdminAPI.Controllers;

[ApiController]
[Area("AdminAPI")]
[Authorize(Policy = AdminApiAuthentication.Policy)]
[EnableRateLimiting(RateLimitPolicies.AdminApi)]
[Route("api/cluster")]
public sealed class ClusterController(
    ClusterManagementService clusterService,
    ClusterReplicationHealerRunner healerRunner,
    ClusterPendingDeletionRunner pendingDeletionRunner) : BaseController
{
    [HttpGet("status")]
    public async Task<ActionResult<ClusterOverview>> GetStatus(CancellationToken cancellationToken) =>
        Ok(await clusterService.GetOverviewAsync(cancellationToken));

    [HttpPut("settings")]
    public async Task<IActionResult> UpdatePolicy(
        [FromBody] ClusterPolicyUpdateRequest model,
        CancellationToken cancellationToken)
    {
        try
        {
            var policy = await clusterService.UpdatePolicyAsync(model, ActorName, cancellationToken);
            return Ok(policy);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpPost("nodes/{nodeId}/drain")]
    public Task<IActionResult> DrainNode(string nodeId, CancellationToken cancellationToken) =>
        ChangeNodeStatusAsync(nodeId, ClusterNodeStatus.Draining, cancellationToken);

    [HttpPost("nodes/{nodeId}/activate")]
    public Task<IActionResult> ActivateNode(string nodeId, CancellationToken cancellationToken) =>
        ChangeNodeStatusAsync(nodeId, ClusterNodeStatus.Healthy, cancellationToken);

    [HttpDelete("nodes/{nodeId}")]
    public async Task<IActionResult> RemoveNode(string nodeId, CancellationToken cancellationToken)
    {
        try
        {
            await clusterService.RemoveNodeAsync(nodeId, ActorName, cancellationToken);
            return NoContent();
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { error = ex.Message });
        }
    }

    [HttpPost("join-tokens")]
    public async Task<IActionResult> CreateJoinToken(
        [FromBody] CreateJoinTokenRequest model,
        CancellationToken cancellationToken)
    {
        try
        {
            var bundle = await clusterService.CreateJoinTokenAsync(model, ActorName, cancellationToken);
            return Ok(bundle);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { error = ex.Message });
        }
    }

    [HttpPost("heal")]
    public async Task<ActionResult<ReplicationHealResult>> TriggerHeal(CancellationToken cancellationToken) =>
        Ok(await healerRunner.RunOnceAsync(cancellationToken: cancellationToken));

    [HttpPost("gc")]
    public async Task<ActionResult<PendingDeletionRunResult>> TriggerPendingDeletions(CancellationToken cancellationToken) =>
        Ok(await pendingDeletionRunner.RunOnceAsync(cancellationToken: cancellationToken));

    private string ActorName => User.Identity?.Name ?? "admin";

    private async Task<IActionResult> ChangeNodeStatusAsync(
        string nodeId,
        ClusterNodeStatus status,
        CancellationToken cancellationToken)
    {
        try
        {
            var node = await clusterService.SetNodeStatusAsync(nodeId, status, ActorName, cancellationToken);
            return Ok(node);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { error = ex.Message });
        }
    }
}
