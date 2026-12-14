using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Authentication;
using EazyStorage.Service.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using BucketEntity = EazyStorage.Infrastructure.Entities.Bucket;

namespace EazyStorage.Service.Areas.ApiKeys.Controllers;

public sealed record ApiKeysIndexViewModel(
    IReadOnlyList<ApiKey> ApiKeys,
    IReadOnlyList<BucketEntity> Buckets);

public sealed record ApiKeyEditViewModel(
    ApiKey ApiKey,
    IReadOnlyList<BucketEntity> Buckets);

[Area("ApiKeys")]
[Authorize(Roles = RoleNames.Admin)]
[Route("/ApiKeys")]
public sealed class HomeController(IApiKeyService apiKeyService) : BaseController
{
    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        var keys = await apiKeyService.ListAsync(cancellationToken);
        var buckets = await Db.Buckets.AsNoTracking().OrderBy(x => x.Name).ToListAsync(cancellationToken);
        return View(new ApiKeysIndexViewModel(keys, buckets));
    }

    [HttpPost("Create")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(
        string name,
        string? description,
        bool allBuckets,
        string globalPermission,
        Dictionary<Guid, string>? bucketPermissions,
        DateTime? expiresUtc,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.TryParse<ApiKeyPermission>(globalPermission, ignoreCase: true, out var parsedGlobal))
            parsedGlobal = ApiKeyPermission.ReadOnly;

        var grants = ParseBucketGrants(bucketPermissions);
        var result = await apiKeyService.CreateAsync(
            new CreateApiKeyInput(name, description, allBuckets, parsedGlobal, grants, expiresUtc),
            User.Identity?.Name ?? "admin",
            cancellationToken);

        if (!result.Succeeded)
        {
            TempData["ApiKeyError"] = result.Error;
            return RedirectToAction(nameof(Index));
        }

        TempData["ApiKeySuccess"] = $"API key '{result.ApiKey!.Name}' created. Copy the secret key now — it will not be shown again.";
        TempData["RevealedKeyName"] = result.ApiKey.Name;
        TempData["RevealedAccessKey"] = result.ApiKey.AccessKey;
        TempData["RevealedSecretKey"] = result.PlaintextSecret;
        return RedirectToAction(nameof(Index));
    }

    [HttpGet("{id:guid}/Edit")]
    public async Task<IActionResult> Edit(Guid id, CancellationToken cancellationToken)
    {
        var key = await apiKeyService.GetByIdAsync(id, cancellationToken);
        if (key is null) return NotFound();
        if (key.IsSystemManaged || key.RevokedUtc is not null)
        {
            TempData["ApiKeyError"] = key.IsSystemManaged
                ? "The environment-managed default API key cannot be edited."
                : "Revoked API keys cannot be edited.";
            return RedirectToAction(nameof(Index));
        }

        var buckets = await Db.Buckets.AsNoTracking().OrderBy(x => x.Name).ToListAsync(cancellationToken);
        return View(new ApiKeyEditViewModel(key, buckets));
    }

    [HttpPost("{id:guid}/Edit")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(
        Guid id,
        string name,
        string? description,
        bool allBuckets,
        string globalPermission,
        Dictionary<Guid, string>? bucketPermissions,
        DateTime? expiresUtc,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.TryParse<ApiKeyPermission>(globalPermission, ignoreCase: true, out var parsedGlobal))
            parsedGlobal = ApiKeyPermission.ReadOnly;

        var grants = ParseBucketGrants(bucketPermissions);
        var result = await apiKeyService.UpdateAsync(
            id,
            new UpdateApiKeyInput(name, description, allBuckets, parsedGlobal, grants, expiresUtc),
            User.Identity?.Name ?? "admin",
            cancellationToken);

        if (!result.Succeeded)
        {
            TempData["ApiKeyError"] = result.Error;
            return RedirectToAction(nameof(Edit), new { id });
        }

        TempData["ApiKeySuccess"] = $"Updated API key '{result.ApiKey!.Name}'.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost("{id:guid}/Suspend")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Suspend(Guid id, CancellationToken cancellationToken = default)
    {
        var result = await apiKeyService.SuspendAsync(id, User.Identity?.Name ?? "admin", cancellationToken);
        TempData[result.Succeeded ? "ApiKeySuccess" : "ApiKeyError"] =
            result.Succeeded ? $"Suspended API key '{result.ApiKey!.Name}'." : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost("{id:guid}/Resume")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Resume(Guid id, CancellationToken cancellationToken = default)
    {
        var result = await apiKeyService.ResumeAsync(id, User.Identity?.Name ?? "admin", cancellationToken);
        TempData[result.Succeeded ? "ApiKeySuccess" : "ApiKeyError"] =
            result.Succeeded ? $"Resumed API key '{result.ApiKey!.Name}'." : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost("{id:guid}/Rotate")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Rotate(Guid id, int graceHours = 24, CancellationToken cancellationToken = default)
    {
        var result = await apiKeyService.RotateSecretAsync(id, graceHours, User.Identity?.Name ?? "admin", cancellationToken);
        if (!result.Succeeded)
        {
            TempData["ApiKeyError"] = result.Error;
            return RedirectToAction(nameof(Index));
        }

        TempData["ApiKeySuccess"] = graceHours > 0
            ? $"Rotated secret for '{result.ApiKey!.Name}'. Previous secret remains valid for {graceHours}h."
            : $"Rotated secret for '{result.ApiKey!.Name}'. Previous secret was invalidated immediately.";
        TempData["RevealedKeyName"] = result.ApiKey.Name;
        TempData["RevealedAccessKey"] = result.ApiKey.AccessKey;
        TempData["RevealedSecretKey"] = result.PlaintextSecret;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost("{id:guid}/ClearPreviousSecret")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ClearPreviousSecret(Guid id, CancellationToken cancellationToken = default)
    {
        var result = await apiKeyService.ClearPreviousSecretAsync(id, User.Identity?.Name ?? "admin", cancellationToken);
        TempData[result.Succeeded ? "ApiKeySuccess" : "ApiKeyError"] =
            result.Succeeded ? $"Cleared grace-period previous secret for '{result.ApiKey!.Name}'." : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost("{id:guid}/Revoke")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Revoke(Guid id, string? reason, CancellationToken cancellationToken = default)
    {
        var result = await apiKeyService.RevokeAsync(id, reason, User.Identity?.Name ?? "admin", cancellationToken);
        TempData[result.Succeeded ? "ApiKeySuccess" : "ApiKeyError"] =
            result.Succeeded ? $"Revoked API key '{result.ApiKey!.Name}'." : result.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost("{id:guid}/Delete")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken = default)
    {
        var result = await apiKeyService.DeleteAsync(id, User.Identity?.Name ?? "admin", cancellationToken);
        TempData[result.Succeeded ? "ApiKeySuccess" : "ApiKeyError"] =
            result.Succeeded ? $"Deleted revoked API key '{result.ApiKey!.Name}'." : result.Error;
        return RedirectToAction(nameof(Index));
    }

    private static List<ApiKeyBucketGrantInput> ParseBucketGrants(Dictionary<Guid, string>? bucketPermissions)
    {
        var grants = new List<ApiKeyBucketGrantInput>();
        if (bucketPermissions is null) return grants;

        foreach (var (bucketId, permissionText) in bucketPermissions)
        {
            if (string.IsNullOrWhiteSpace(permissionText) || string.Equals(permissionText, "None", StringComparison.OrdinalIgnoreCase))
                continue;
            if (Enum.TryParse<ApiKeyPermission>(permissionText, ignoreCase: true, out var permission))
                grants.Add(new ApiKeyBucketGrantInput(bucketId, permission));
        }

        return grants;
    }
}
