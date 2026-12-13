using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Areas.AdminAPI.Models;
using EazyStorage.Service.Authentication;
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
[Route("api/apikeys")]
public sealed class ApiKeysController(IApiKeyService apiKeyService) : BaseController
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<ApiKeyApiResponse>>> List(CancellationToken cancellationToken)
    {
        var keys = await apiKeyService.ListAsync(cancellationToken);
        return Ok(keys.Select(ApiKeyApiResponse.From).ToList());
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ApiKeyApiResponse>> Get(Guid id, CancellationToken cancellationToken)
    {
        var key = await apiKeyService.GetByIdAsync(id, cancellationToken);
        return key is null ? NotFound() : Ok(ApiKeyApiResponse.From(key));
    }

    [HttpPost]
    public async Task<ActionResult<ApiKeySecretApiResponse>> Create(
        CreateApiKeyApiRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryParsePermission(request.GlobalPermission, out var globalPermission))
            return BadRequest("GlobalPermission must be ReadOnly, ReadWrite, or FullAccess.");

        if (!TryParseGrants(request.BucketGrants, out var grants, out var grantError))
            return BadRequest(grantError);

        var result = await apiKeyService.CreateAsync(
            new CreateApiKeyInput(
                request.Name,
                request.Description,
                request.AllBuckets,
                globalPermission,
                grants,
                request.ExpiresUtc),
            User.Identity?.Name ?? "admin",
            cancellationToken);

        if (!result.Succeeded) return MapError(result);
        var response = new ApiKeySecretApiResponse(ApiKeyApiResponse.From(result.ApiKey!), result.PlaintextSecret!);
        return CreatedAtAction(nameof(Get), new { id = response.ApiKey.Id }, response);
    }

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<ApiKeyApiResponse>> Update(
        Guid id,
        UpdateApiKeyApiRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryParsePermission(request.GlobalPermission, out var globalPermission))
            return BadRequest("GlobalPermission must be ReadOnly, ReadWrite, or FullAccess.");

        if (!TryParseGrants(request.BucketGrants, out var grants, out var grantError))
            return BadRequest(grantError);

        var result = await apiKeyService.UpdateAsync(
            id,
            new UpdateApiKeyInput(
                request.Name,
                request.Description,
                request.AllBuckets,
                globalPermission,
                grants,
                request.ExpiresUtc),
            User.Identity?.Name ?? "admin",
            cancellationToken);

        return result.Succeeded ? Ok(ApiKeyApiResponse.From(result.ApiKey!)) : MapError(result);
    }

    [HttpPost("{id:guid}/suspend")]
    public async Task<ActionResult<ApiKeyApiResponse>> Suspend(Guid id, CancellationToken cancellationToken)
    {
        var result = await apiKeyService.SuspendAsync(id, User.Identity?.Name ?? "admin", cancellationToken);
        return result.Succeeded ? Ok(ApiKeyApiResponse.From(result.ApiKey!)) : MapError(result);
    }

    [HttpPost("{id:guid}/resume")]
    public async Task<ActionResult<ApiKeyApiResponse>> Resume(Guid id, CancellationToken cancellationToken)
    {
        var result = await apiKeyService.ResumeAsync(id, User.Identity?.Name ?? "admin", cancellationToken);
        return result.Succeeded ? Ok(ApiKeyApiResponse.From(result.ApiKey!)) : MapError(result);
    }

    [HttpPost("{id:guid}/rotate")]
    public async Task<ActionResult<ApiKeySecretApiResponse>> Rotate(
        Guid id,
        RotateApiKeyApiRequest? request,
        CancellationToken cancellationToken)
    {
        var graceHours = request?.GraceHours ?? 24;
        var result = await apiKeyService.RotateSecretAsync(id, graceHours, User.Identity?.Name ?? "admin", cancellationToken);
        return result.Succeeded
            ? Ok(new ApiKeySecretApiResponse(ApiKeyApiResponse.From(result.ApiKey!), result.PlaintextSecret!))
            : MapError(result);
    }

    [HttpDelete("{id:guid}/previous-secret")]
    public async Task<ActionResult<ApiKeyApiResponse>> ClearPreviousSecret(Guid id, CancellationToken cancellationToken)
    {
        var result = await apiKeyService.ClearPreviousSecretAsync(id, User.Identity?.Name ?? "admin", cancellationToken);
        return result.Succeeded ? Ok(ApiKeyApiResponse.From(result.ApiKey!)) : MapError(result);
    }

    [HttpPost("{id:guid}/revoke")]
    public async Task<ActionResult<ApiKeyApiResponse>> Revoke(
        Guid id,
        RevokeApiKeyApiRequest? request,
        CancellationToken cancellationToken)
    {
        var result = await apiKeyService.RevokeAsync(id, request?.Reason, User.Identity?.Name ?? "admin", cancellationToken);
        return result.Succeeded ? Ok(ApiKeyApiResponse.From(result.ApiKey!)) : MapError(result);
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var result = await apiKeyService.DeleteAsync(id, User.Identity?.Name ?? "admin", cancellationToken);
        return result.Succeeded ? NoContent() : MapError(result);
    }

    private static bool TryParsePermission(string? value, out ApiKeyPermission permission) =>
        Enum.TryParse(value?.Trim(), ignoreCase: true, out permission) && Enum.IsDefined(permission);

    private static bool TryParseGrants(
        IReadOnlyList<ApiKeyBucketGrantModel>? models,
        out List<ApiKeyBucketGrantInput> grants,
        out string error)
    {
        grants = [];
        error = string.Empty;
        if (models is null) return true;

        foreach (var item in models)
        {
            if (item.BucketId == Guid.Empty)
            {
                error = "BucketId is required for every bucket permission grant.";
                return false;
            }

            if (!TryParsePermission(item.Permission, out var permission))
            {
                error = "Bucket grant permission must be ReadOnly or ReadWrite.";
                return false;
            }

            grants.Add(new ApiKeyBucketGrantInput(item.BucketId, permission));
        }

        return true;
    }

    private ActionResult MapError(ApiKeyMutationResult result) => result.ErrorKind switch
    {
        ApiKeyMutationErrorKind.NotFound => NotFound(result.Error),
        ApiKeyMutationErrorKind.Validation => BadRequest(result.Error),
        ApiKeyMutationErrorKind.Conflict => Conflict(result.Error),
        ApiKeyMutationErrorKind.Forbidden => StatusCode(StatusCodes.Status403Forbidden, result.Error),
        _ => BadRequest(result.Error)
    };
}
