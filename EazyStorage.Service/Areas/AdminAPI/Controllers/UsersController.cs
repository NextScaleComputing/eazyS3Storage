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
[Route("api/users")]
public sealed class UsersController(IUserService userService) : BaseController
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<UserApiResponse>>> List(CancellationToken cancellationToken)
    {
        var users = await userService.ListAsync(cancellationToken);
        return Ok(users.Select(UserApiResponse.From).ToList());
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<UserApiResponse>> Get(Guid id, CancellationToken cancellationToken)
    {
        var user = await userService.GetByIdAsync(id, cancellationToken);
        return user is null ? NotFound() : Ok(UserApiResponse.From(user));
    }

    [HttpPost]
    public async Task<ActionResult<UserApiResponse>> Create(
        CreateUserApiRequest request,
        CancellationToken cancellationToken)
    {
        if (!RoleNames.TryParse(request.Role, out var role))
            return BadRequest("Role must be Admin, Operator, or Viewer.");

        var result = await userService.CreateAsync(
            new CreateUserRequestData(request.Username, request.Password, role, request.DisplayName, request.IsEnabled),
            User.Identity?.Name ?? "admin",
            cancellationToken);

        if (!result.Succeeded) return MapError(result);
        var response = UserApiResponse.From(result.User!);
        return CreatedAtAction(nameof(Get), new { id = response.Id }, response);
    }

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<UserApiResponse>> Update(
        Guid id,
        UpdateUserApiRequest request,
        CancellationToken cancellationToken)
    {
        if (!RoleNames.TryParse(request.Role, out var role))
            return BadRequest("Role must be Admin, Operator, or Viewer.");

        var result = await userService.UpdateAsync(
            id,
            new UpdateUserRequestData(request.DisplayName, role, request.IsEnabled),
            User.Identity?.Name ?? "admin",
            cancellationToken);

        return result.Succeeded ? Ok(UserApiResponse.From(result.User!)) : MapError(result);
    }

    [HttpPost("{id:guid}/reset-password")]
    public async Task<ActionResult<UserApiResponse>> ResetPassword(
        Guid id,
        ResetUserPasswordApiRequest request,
        CancellationToken cancellationToken)
    {
        var result = await userService.ResetPasswordAsync(
            id,
            request.NewPassword,
            User.Identity?.Name ?? "admin",
            cancellationToken);

        return result.Succeeded ? Ok(UserApiResponse.From(result.User!)) : MapError(result);
    }

    [HttpPost("{id:guid}/unlock")]
    public async Task<ActionResult<UserApiResponse>> Unlock(Guid id, CancellationToken cancellationToken)
    {
        var result = await userService.UnlockAsync(id, User.Identity?.Name ?? "admin", cancellationToken);
        return result.Succeeded ? Ok(UserApiResponse.From(result.User!)) : MapError(result);
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var result = await userService.DeleteAsync(id, User.Identity?.Name ?? "admin", cancellationToken);
        return result.Succeeded ? NoContent() : MapError(result);
    }

    private ActionResult MapError(UserMutationResult result) => result.ErrorKind switch
    {
        UserMutationErrorKind.NotFound => NotFound(result.Error),
        UserMutationErrorKind.Validation => BadRequest(result.Error),
        UserMutationErrorKind.Conflict => Conflict(result.Error),
        UserMutationErrorKind.Forbidden => StatusCode(StatusCodes.Status403Forbidden, result.Error),
        _ => BadRequest(result.Error)
    };
}
