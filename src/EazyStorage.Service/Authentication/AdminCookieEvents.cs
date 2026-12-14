using System.Security.Claims;
using EazyStorage.Infrastructure.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Authentication;

public sealed class AdminCookieEvents(
    AdminCredentialValidator validator,
    IServiceProvider services) : CookieAuthenticationEvents
{
    /// <summary>Rejects revoked, disabled, locked-out, or stale sessions whose SecurityStamp or role changed.</summary>
    public override async Task ValidatePrincipal(CookieValidatePrincipalContext context)
    {
        var principal = context.Principal;
        if (principal is null)
        {
            await RejectAsync(context);
            return;
        }

        var userIdText = principal.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        var stampClaim = principal.FindFirst(AdminCredentialValidator.SecurityStampClaim)?.Value;
        var roleClaim = principal.FindFirst(ClaimTypes.Role)?.Value;

        if (Guid.TryParse(userIdText, out var userId) && !string.IsNullOrWhiteSpace(stampClaim))
        {
            var db = services.GetService<StorageDbContext>();
            if (db is null)
            {
                await RejectAsync(context);
                return;
            }

            var user = await db.Users
                .AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == userId, context.HttpContext.RequestAborted);

            if (user is null
                || !user.IsEnabled
                || (user.LockoutEndUtc is { } lockoutEnd && lockoutEnd > DateTime.UtcNow)
                || !string.Equals(user.SecurityStamp, stampClaim, StringComparison.Ordinal)
                || !string.Equals(RoleNames.ToRoleName(user.Role), roleClaim, StringComparison.Ordinal))
            {
                await RejectAsync(context);
            }

            return;
        }

        // Legacy single-key cookie fallback check
        var version = validator.GetKeyVersion();
        if (version is null || principal.FindFirst(AdminCredentialValidator.KeyVersionClaim)?.Value != version)
            await RejectAsync(context);
    }

    private static async Task RejectAsync(CookieValidatePrincipalContext context)
    {
        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    }
}
