using System.Security.Claims;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Authentication;
using EazyStorage.Service.Configuration;
using EazyStorage.Service.Controllers;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace EazyStorage.Service.Areas.Authen.Controllers;

[Area("Authen")]
[Authorize(AuthenticationSchemes = CookieAuthenticationDefaults.AuthenticationScheme)]
public partial class HomeController(IUserService userService) : BaseController
{
    [AllowAnonymous]
    public IActionResult Index() => RedirectToAction(nameof(SignIn));

    [AllowAnonymous]
    [HttpGet("/login")]
    public IActionResult SignIn(string? returnUrl = null)
    {
        ViewData["ReturnUrl"] = returnUrl;
        return View();
    }

    [AllowAnonymous]
    [HttpPost("/login")]
    [EnableRateLimiting(RateLimitPolicies.Login)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SignIn(
        string username,
        string password,
        string? returnUrl = null,
        CancellationToken cancellationToken = default)
    {
        var trimmedUsername = username?.Trim() ?? string.Empty;
        var result = await userService.AuthenticateAsync(trimmedUsername, password ?? string.Empty, cancellationToken);
        if (!result.Succeeded || result.User is null)
        {
            await AuditLogs.WriteAsync(
                "UserLoginFailed",
                actor: string.IsNullOrWhiteSpace(trimmedUsername) ? "anonymous" : trimmedUsername,
                details: result.IsLockedOut ? "LockedOut" : "InvalidCredentials",
                cancellationToken: cancellationToken);
            ModelState.AddModelError(string.Empty, result.FailureReason ?? "Invalid username or password.");
            ViewData["ReturnUrl"] = returnUrl;
            ViewData["Username"] = trimmedUsername;
            return View();
        }

        await SignInUserAsync(result.User);
        await AuditLogs.WriteAsync(
            "UserLogin",
            actor: result.User.Username,
            details: $"Role={result.User.Role}",
            cancellationToken: cancellationToken);

        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
            return Redirect(returnUrl);

        return RedirectToAction("Dashboard", "Home", new { area = "DashBoard" })!;
    }

    [AllowAnonymous]
    [HttpGet("/access-denied")]
    public IActionResult AccessDenied()
    {
        Response.StatusCode = StatusCodes.Status403Forbidden;
        return View();
    }

    [HttpGet("/account/password")]
    public async Task<IActionResult> ChangePassword(CancellationToken cancellationToken)
    {
        var user = await GetCurrentUserAsync(cancellationToken);
        if (user is null) return RedirectToAction(nameof(SignIn));
        ViewData["IsSystemManaged"] = user.IsSystemManaged;
        ViewData["Username"] = user.Username;
        ViewData["Role"] = RoleNames.ToRoleName(user.Role);
        return View();
    }

    [HttpPost("/account/password")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ChangePassword(
        string currentPassword,
        string newPassword,
        string confirmPassword,
        CancellationToken cancellationToken)
    {
        var user = await GetCurrentUserAsync(cancellationToken);
        if (user is null) return RedirectToAction(nameof(SignIn));

        ViewData["IsSystemManaged"] = user.IsSystemManaged;
        ViewData["Username"] = user.Username;
        ViewData["Role"] = RoleNames.ToRoleName(user.Role);

        if (!string.Equals(newPassword, confirmPassword, StringComparison.Ordinal))
        {
            ModelState.AddModelError(string.Empty, "New password and confirmation do not match.");
            return View();
        }

        var result = await userService.ChangeOwnPasswordAsync(user.Id, currentPassword, newPassword, cancellationToken);
        if (!result.Succeeded || result.User is null)
        {
            ModelState.AddModelError(string.Empty, result.Error ?? "Could not change password.");
            return View();
        }

        await SignInUserAsync(result.User);
        TempData["AccountSuccess"] = "Your password has been updated and other active sessions were signed out.";
        return RedirectToAction(nameof(ChangePassword));
    }

    [HttpPost("/logout")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        await AuditLogs.WriteAsync("UserLogout", actor: User.Identity?.Name ?? "unknown");
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return RedirectToAction(nameof(SignIn));
    }

    private async Task<User?> GetCurrentUserAsync(CancellationToken cancellationToken)
    {
        var idClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return Guid.TryParse(idClaim, out var userId)
            ? await userService.GetByIdAsync(userId, cancellationToken)
            : null;
    }

    private async Task SignInUserAsync(User user)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.Username),
            new(ClaimTypes.Role, RoleNames.ToRoleName(user.Role)),
            new(AdminCredentialValidator.SecurityStampClaim, user.SecurityStamp)
        };

        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(identity));
    }
}
