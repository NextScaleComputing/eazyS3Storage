using System.Text.Json;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Authentication;
using EazyStorage.Service.Cluster;
using EazyStorage.Service.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EazyStorage.Service.Areas.Cluster.Controllers;

[Area("Cluster")]
[Authorize(Roles = RoleNames.Admin)]
[Route("Cluster")]
public sealed class HomeController(
    ClusterManagementService clusterService,
    ClusterReplicationHealerRunner healerRunner,
    ClusterPendingDeletionRunner pendingDeletionRunner) : BaseController
{
    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        var overview = await clusterService.GetOverviewAsync(cancellationToken);
        if (TempData["GeneratedJoinBundle"] is string bundleJson)
            ViewData["GeneratedJoinBundle"] = JsonSerializer.Deserialize<GeneratedJoinBundle>(bundleJson);
        return View(overview);
    }

    [HttpPost("Policy")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdatePolicy(
        [FromForm] ClusterPolicyUpdateRequest model,
        CancellationToken cancellationToken)
    {
        try
        {
            await clusterService.UpdatePolicyAsync(model, ActorName, cancellationToken);
            TempData["ClusterSuccess"] = $"Saved replication policy (R={model.DesiredReplicationFactor}, W={model.MinWriteQuorum}).";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            TempData["ClusterError"] = ex.Message;
        }
        return RedirectToAction(nameof(Index));
    }

    [HttpPost("Nodes/{nodeId}/Drain")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> DrainNode(string nodeId, CancellationToken cancellationToken) =>
        ChangeNodeStatusAsync(nodeId, ClusterNodeStatus.Draining, $"Node '{nodeId}' marked as Draining. Background healer will relocate its replicas.", cancellationToken);

    [HttpPost("Nodes/{nodeId}/Activate")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> ActivateNode(string nodeId, CancellationToken cancellationToken) =>
        ChangeNodeStatusAsync(nodeId, ClusterNodeStatus.Healthy, $"Node '{nodeId}' activated as Healthy.", cancellationToken);

    [HttpPost("Nodes/{nodeId}/Remove")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RemoveNode(string nodeId, CancellationToken cancellationToken)
    {
        try
        {
            await clusterService.RemoveNodeAsync(nodeId, ActorName, cancellationToken);
            TempData["ClusterSuccess"] = $"Removed node '{nodeId}' from cluster membership.";
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException)
        {
            TempData["ClusterError"] = ex.Message;
        }
        return RedirectToAction(nameof(Index));
    }

    [HttpPost("JoinToken")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> GenerateJoinToken(
        [FromForm] CreateJoinTokenRequest model,
        CancellationToken cancellationToken)
    {
        try
        {
            var bundle = await clusterService.CreateJoinTokenAsync(model, ActorName, cancellationToken);
            TempData["GeneratedJoinBundle"] = JsonSerializer.Serialize(bundle);
            TempData["ClusterSuccess"] = $"Generated join configuration for '{bundle.TargetNodeId}' (valid until {bundle.ExpiresUtc:HH:mm} UTC).";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            TempData["ClusterError"] = ex.Message;
        }
        return RedirectToAction(nameof(Index));
    }

    [HttpPost("Heal")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RunHealer(CancellationToken cancellationToken)
    {
        var result = await healerRunner.RunOnceAsync(cancellationToken: cancellationToken);
        TempData["ClusterSuccess"] = result.SkippedNotLeader
            ? "Another node currently holds the replication healer lease."
            : $"Replication pass finished: {result.ReplicasCreated} created, {result.DrainedReplicasRemoved} drained, {result.FailedAttempts} failed.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost("Gc")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RunPendingDeletions(CancellationToken cancellationToken)
    {
        var result = await pendingDeletionRunner.RunOnceAsync(cancellationToken: cancellationToken);
        TempData["ClusterSuccess"] = result.SkippedNotLeader
            ? "Another node currently holds the pending-deletions lease."
            : $"Pending deletions pass finished: {result.DeletedCount} deleted, {result.SkippedReferencedCount} skipped, {result.DeferredCount} deferred.";
        return RedirectToAction(nameof(Index));
    }

    private string ActorName => User.Identity?.Name ?? "admin";

    private async Task<IActionResult> ChangeNodeStatusAsync(
        string nodeId,
        ClusterNodeStatus status,
        string successMessage,
        CancellationToken cancellationToken)
    {
        try
        {
            await clusterService.SetNodeStatusAsync(nodeId, status, ActorName, cancellationToken);
            TempData["ClusterSuccess"] = successMessage;
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException)
        {
            TempData["ClusterError"] = ex.Message;
        }
        return RedirectToAction(nameof(Index));
    }
}
