using EazyStorage.Service.Authentication;
using EazyStorage.Service.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EazyStorage.Service.Areas.Users.Controllers;

[Area("Users")]
[Authorize(Roles = RoleNames.Admin)]
[Route("/Users")]
public sealed class HomeController(IUserService userService) : BaseController
{
    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        var users = await userService.ListAsync(cancellationToken);
        return View(users);
    }

    [HttpPost("Create")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(
        string username,
        string? displayName,
        string password,
        string role,
        bool isEnabled = true,
        CancellationToken cancellationToken = default)
    {
        if (!RoleNames.TryParse(role, out var parsedRole))
        {
            TempData["UserError"] = "Invalid role selected.";
            return RedirectToAction(nameof(Index));
        }

        var result = await userService.CreateAsync(
            new CreateUserRequestData(username, password, parsedRole, displayName, isEnabled),
            User.Identity?.Name ?? "admin",
            cancellationToken);

        if (result.Succeeded)
            TempData["UserSuccess"] = $"Created user '{result.User!.Username}' ({RoleNames.ToRoleName(result.User.Role)}).";
        else
            TempData["UserError"] = result.Error;

        return RedirectToAction(nameof(Index));
    }

    [HttpPost("{id:guid}/Update")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Update(
        Guid id,
        string? displayName,
        string role,
        bool isEnabled,
        CancellationToken cancellationToken = default)
    {
        if (!RoleNames.TryParse(role, out var parsedRole))
        {
            TempData["UserError"] = "Invalid role selected.";
            return RedirectToAction(nameof(Index));
        }

        var result = await userService.UpdateAsync(
            id,
            new UpdateUserRequestData(displayName, parsedRole, isEnabled),
            User.Identity?.Name ?? "admin",
            cancellationToken);

        if (result.Succeeded)
            TempData["UserSuccess"] = $"Updated user '{result.User!.Username}'.";
        else
            TempData["UserError"] = result.Error;

        return RedirectToAction(nameof(Index));
    }

    [HttpPost("{id:guid}/ResetPassword")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ResetPassword(
        Guid id,
        string newPassword,
        CancellationToken cancellationToken = default)
    {
        var result = await userService.ResetPasswordAsync(
            id,
            newPassword,
            User.Identity?.Name ?? "admin",
            cancellationToken);

        if (result.Succeeded)
            TempData["UserSuccess"] = $"Password reset for '{result.User!.Username}'. Existing sessions have been signed out.";
        else
            TempData["UserError"] = result.Error;

        return RedirectToAction(nameof(Index));
    }

    [HttpPost("{id:guid}/Unlock")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Unlock(Guid id, CancellationToken cancellationToken = default)
    {
        var result = await userService.UnlockAsync(id, User.Identity?.Name ?? "admin", cancellationToken);
        if (result.Succeeded)
            TempData["UserSuccess"] = $"Unlocked user '{result.User!.Username}'.";
        else
            TempData["UserError"] = result.Error;

        return RedirectToAction(nameof(Index));
    }

    [HttpPost("{id:guid}/Delete")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken = default)
    {
        var result = await userService.DeleteAsync(id, User.Identity?.Name ?? "admin", cancellationToken);
        if (result.Succeeded)
            TempData["UserSuccess"] = $"Deleted user '{result.User!.Username}'.";
        else
            TempData["UserError"] = result.Error;

        return RedirectToAction(nameof(Index));
    }
}
