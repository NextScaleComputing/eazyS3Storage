using System.Security.Cryptography;
using EazyStorage.Infrastructure.Data;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Operations;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Authentication;

public sealed record UserAuthenticationResult(
    bool Succeeded,
    User? User = null,
    string? FailureReason = null,
    bool IsLockedOut = false,
    DateTime? LockoutEndUtc = null);

public sealed record CreateUserRequestData(
    string Username,
    string Password,
    UserRole Role,
    string? DisplayName = null,
    bool IsEnabled = true);

public sealed record UpdateUserRequestData(
    string? DisplayName,
    UserRole Role,
    bool IsEnabled);

public sealed record UserMutationResult(
    bool Succeeded,
    User? User = null,
    string? Error = null,
    UserMutationErrorKind ErrorKind = UserMutationErrorKind.None);

public enum UserMutationErrorKind
{
    None,
    NotFound,
    Validation,
    Conflict,
    Forbidden
}

public interface IUserService
{
    Task<User> SyncSystemAdminAsync(CancellationToken cancellationToken);
    Task<UserAuthenticationResult> AuthenticateAsync(string username, string password, CancellationToken cancellationToken);
    Task<IReadOnlyList<User>> ListAsync(CancellationToken cancellationToken);
    Task<User?> GetByIdAsync(Guid id, CancellationToken cancellationToken);
    Task<User?> GetByUsernameAsync(string username, CancellationToken cancellationToken);
    Task<UserMutationResult> CreateAsync(CreateUserRequestData request, string actor, CancellationToken cancellationToken);
    Task<UserMutationResult> UpdateAsync(Guid id, UpdateUserRequestData request, string actor, CancellationToken cancellationToken);
    Task<UserMutationResult> ResetPasswordAsync(Guid id, string newPassword, string actor, CancellationToken cancellationToken);
    Task<UserMutationResult> ChangeOwnPasswordAsync(Guid id, string currentPassword, string newPassword, CancellationToken cancellationToken);
    Task<UserMutationResult> UnlockAsync(Guid id, string actor, CancellationToken cancellationToken);
    Task<UserMutationResult> DeleteAsync(Guid id, string actor, CancellationToken cancellationToken);
}

public sealed class UserService(
    StorageDbContext db,
    IConfiguration configuration,
    IAuditLogWriter auditLogs,
    ILogger<UserService> logger,
    IAlertWebhookService? alertWebhooks = null) : IUserService
{
    public const int MaxFailedLoginAttempts = 5;
    public const int MinPasswordLength = 8;
    public const int MaxPasswordLength = 2048;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);

    private static readonly PasswordHasher<User> PasswordHasher = new();

    public async Task<User> SyncSystemAdminAsync(CancellationToken cancellationToken)
    {
        var username = AdminCredentialValidator.GetAdminUsername(configuration);
        var password = AdminCredentialValidator.GetAdminPassword(configuration);
        if (username.Length > 64)
            throw new InvalidOperationException("Configured Admin:Username must be 64 characters or fewer.");
        if (string.IsNullOrWhiteSpace(password) || password.Length > MaxPasswordLength)
            throw new InvalidOperationException(AdminCredentialValidator.Message("RequiredKey"));

        var now = DateTime.UtcNow;
        var existingByName = await db.Users.SingleOrDefaultAsync(x => x.Username == username, cancellationToken);
        var previousManaged = await db.Users
            .Where(x => x.IsSystemManaged && x.Username != username)
            .ToListAsync(cancellationToken);

        foreach (var oldManaged in previousManaged)
        {
            oldManaged.IsSystemManaged = false;
            oldManaged.UpdatedUtc = now;
        }

        if (existingByName is null)
        {
            var admin = new User
            {
                Id = Guid.NewGuid(),
                Username = username,
                DisplayName = "System Administrator",
                PasswordHash = string.Empty,
                Role = UserRole.Admin,
                IsEnabled = true,
                IsSystemManaged = true,
                SecurityStamp = GenerateSecurityStamp(),
                CreatedUtc = now,
                UpdatedUtc = now
            };
            admin.PasswordHash = PasswordHasher.HashPassword(admin, password);
            db.Users.Add(admin);
            await db.SaveChangesAsync(cancellationToken);
            logger.LogInformation("Created environment-managed admin user '{Username}'.", username);
            return admin;
        }

        var passwordChanged = PasswordHasher.VerifyHashedPassword(existingByName, existingByName.PasswordHash, password)
            == PasswordVerificationResult.Failed;

        existingByName.Role = UserRole.Admin;
        existingByName.IsEnabled = true;
        existingByName.IsSystemManaged = true;
        existingByName.FailedLoginAttempts = 0;
        existingByName.LockoutEndUtc = null;
        if (string.IsNullOrWhiteSpace(existingByName.DisplayName))
            existingByName.DisplayName = "System Administrator";

        if (passwordChanged)
        {
            existingByName.PasswordHash = PasswordHasher.HashPassword(existingByName, password);
            existingByName.SecurityStamp = GenerateSecurityStamp();
            existingByName.UpdatedUtc = now;
            logger.LogInformation("Updated environment-managed admin user '{Username}' password from configuration.", username);
        }
        else if (db.Entry(existingByName).State == EntityState.Modified || previousManaged.Count > 0)
        {
            existingByName.UpdatedUtc = now;
        }

        await db.SaveChangesAsync(cancellationToken);
        return existingByName;
    }

    public async Task<UserAuthenticationResult> AuthenticateAsync(string username, string password, CancellationToken cancellationToken)
    {
        var normalized = username?.Trim() ?? string.Empty;
        if (normalized.Length == 0 || string.IsNullOrEmpty(password) || password.Length > MaxPasswordLength)
            return new(false, FailureReason: "Invalid username or password.");

        var user = await db.Users.SingleOrDefaultAsync(x => x.Username == normalized, cancellationToken);
        if (user is null)
            return new(false, FailureReason: "Invalid username or password.");

        if (!user.IsEnabled)
            return new(false, FailureReason: "This account is disabled.");

        var now = DateTime.UtcNow;
        if (user.LockoutEndUtc is { } lockoutEnd && lockoutEnd > now)
        {
            return new(
                false,
                FailureReason: $"Account is temporarily locked until {lockoutEnd:u}.",
                IsLockedOut: true,
                LockoutEndUtc: lockoutEnd);
        }

        var verification = PasswordHasher.VerifyHashedPassword(user, user.PasswordHash, password);
        if (verification == PasswordVerificationResult.Failed)
        {
            user.FailedLoginAttempts++;
            if (user.FailedLoginAttempts >= MaxFailedLoginAttempts)
            {
                user.LockoutEndUtc = now.Add(LockoutDuration);
                user.UpdatedUtc = now;
                await db.SaveChangesAsync(cancellationToken);
                await auditLogs.WriteAsync(
                    "UserLockedOut",
                    actor: user.Username,
                    details: $"FailedAttempts={user.FailedLoginAttempts}; LockoutEndUtc={user.LockoutEndUtc:O}",
                    cancellationToken: cancellationToken);
                if (alertWebhooks is not null)
                {
                    await alertWebhooks.SendAsync(
                        "UserLockedOut",
                        "warning",
                        $"User '{user.Username}' locked out after {user.FailedLoginAttempts} failed login attempts.",
                        new { user.Username, user.FailedLoginAttempts, user.LockoutEndUtc },
                        cancellationToken);
                }
                return new(
                    false,
                    FailureReason: $"Account is temporarily locked until {user.LockoutEndUtc:u}.",
                    IsLockedOut: true,
                    LockoutEndUtc: user.LockoutEndUtc);
            }

            user.UpdatedUtc = now;
            await db.SaveChangesAsync(cancellationToken);
            return new(false, FailureReason: "Invalid username or password.");
        }

        if (verification == PasswordVerificationResult.SuccessRehashNeeded)
            user.PasswordHash = PasswordHasher.HashPassword(user, password);

        user.FailedLoginAttempts = 0;
        user.LockoutEndUtc = null;
        user.LastLoginUtc = now;
        await db.SaveChangesAsync(cancellationToken);

        return new(true, User: user);
    }

    public async Task<IReadOnlyList<User>> ListAsync(CancellationToken cancellationToken) =>
        await db.Users
            .AsNoTracking()
            .OrderByDescending(x => x.IsSystemManaged)
            .ThenBy(x => x.Username)
            .ToListAsync(cancellationToken);

    public Task<User?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, cancellationToken);

    public Task<User?> GetByUsernameAsync(string username, CancellationToken cancellationToken)
    {
        var normalized = username.Trim();
        return db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Username == normalized, cancellationToken);
    }

    public async Task<UserMutationResult> CreateAsync(CreateUserRequestData request, string actor, CancellationToken cancellationToken)
    {
        var username = request.Username?.Trim() ?? string.Empty;
        if (!IsValidUsername(username))
            return new(false, Error: "Username must be 3-64 characters and contain only letters, digits, '.', '-', or '_'.", ErrorKind: UserMutationErrorKind.Validation);

        if (!IsValidPassword(request.Password, out var passwordError))
            return new(false, Error: passwordError, ErrorKind: UserMutationErrorKind.Validation);

        if (!Enum.IsDefined(request.Role))
            return new(false, Error: "Invalid role.", ErrorKind: UserMutationErrorKind.Validation);

        if (await db.Users.AnyAsync(x => x.Username == username, cancellationToken))
            return new(false, Error: "That username is already in use.", ErrorKind: UserMutationErrorKind.Conflict);

        var now = DateTime.UtcNow;
        var user = new User
        {
            Id = Guid.NewGuid(),
            Username = username,
            DisplayName = NormalizeOptional(request.DisplayName, 128),
            PasswordHash = string.Empty,
            Role = request.Role,
            IsEnabled = request.IsEnabled,
            IsSystemManaged = false,
            SecurityStamp = GenerateSecurityStamp(),
            CreatedUtc = now,
            UpdatedUtc = now
        };
        user.PasswordHash = PasswordHasher.HashPassword(user, request.Password);

        db.Users.Add(user);
        await db.SaveChangesAsync(cancellationToken);
        await auditLogs.WriteAsync(
            "UserCreated",
            actor: actor,
            details: $"Username={user.Username}; Role={user.Role}; Enabled={user.IsEnabled}",
            cancellationToken: cancellationToken);

        return new(true, User: user);
    }

    public async Task<UserMutationResult> UpdateAsync(Guid id, UpdateUserRequestData request, string actor, CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(request.Role))
            return new(false, Error: "Invalid role.", ErrorKind: UserMutationErrorKind.Validation);

        var user = await db.Users.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (user is null)
            return new(false, Error: "User not found.", ErrorKind: UserMutationErrorKind.NotFound);

        if (user.IsSystemManaged && (request.Role != UserRole.Admin || !request.IsEnabled))
            return new(false, Error: "The environment-managed administrator account cannot be disabled or demoted.", ErrorKind: UserMutationErrorKind.Forbidden);

        if (user.Role == UserRole.Admin && user.IsEnabled && (request.Role != UserRole.Admin || !request.IsEnabled))
        {
            var otherEnabledAdmins = await db.Users.CountAsync(x => x.Id != id && x.Role == UserRole.Admin && x.IsEnabled, cancellationToken);
            if (otherEnabledAdmins == 0)
                return new(false, Error: "At least one enabled administrator account is required.", ErrorKind: UserMutationErrorKind.Conflict);
        }

        var invalidateSessions = user.Role != request.Role || (user.IsEnabled && !request.IsEnabled);
        user.DisplayName = NormalizeOptional(request.DisplayName, 128);
        user.Role = request.Role;
        user.IsEnabled = request.IsEnabled;
        if (invalidateSessions)
            user.SecurityStamp = GenerateSecurityStamp();
        user.UpdatedUtc = DateTime.UtcNow;

        await db.SaveChangesAsync(cancellationToken);
        await auditLogs.WriteAsync(
            "UserUpdated",
            actor: actor,
            details: $"Username={user.Username}; Role={user.Role}; Enabled={user.IsEnabled}",
            cancellationToken: cancellationToken);

        return new(true, User: user);
    }

    public async Task<UserMutationResult> ResetPasswordAsync(Guid id, string newPassword, string actor, CancellationToken cancellationToken)
    {
        if (!IsValidPassword(newPassword, out var passwordError))
            return new(false, Error: passwordError, ErrorKind: UserMutationErrorKind.Validation);

        var user = await db.Users.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (user is null)
            return new(false, Error: "User not found.", ErrorKind: UserMutationErrorKind.NotFound);

        if (user.IsSystemManaged)
            return new(false, Error: "The environment-managed administrator password is controlled via environment configuration.", ErrorKind: UserMutationErrorKind.Forbidden);

        user.PasswordHash = PasswordHasher.HashPassword(user, newPassword);
        user.SecurityStamp = GenerateSecurityStamp();
        user.FailedLoginAttempts = 0;
        user.LockoutEndUtc = null;
        user.UpdatedUtc = DateTime.UtcNow;

        await db.SaveChangesAsync(cancellationToken);
        await auditLogs.WriteAsync(
            "UserPasswordReset",
            actor: actor,
            details: $"Username={user.Username}",
            cancellationToken: cancellationToken);

        return new(true, User: user);
    }

    public async Task<UserMutationResult> ChangeOwnPasswordAsync(Guid id, string currentPassword, string newPassword, CancellationToken cancellationToken)
    {
        if (!IsValidPassword(newPassword, out var passwordError))
            return new(false, Error: passwordError, ErrorKind: UserMutationErrorKind.Validation);

        var user = await db.Users.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (user is null)
            return new(false, Error: "User not found.", ErrorKind: UserMutationErrorKind.NotFound);

        if (user.IsSystemManaged)
            return new(false, Error: "The environment-managed administrator password is controlled via environment configuration.", ErrorKind: UserMutationErrorKind.Forbidden);

        if (string.IsNullOrEmpty(currentPassword) ||
            PasswordHasher.VerifyHashedPassword(user, user.PasswordHash, currentPassword) == PasswordVerificationResult.Failed)
            return new(false, Error: "Current password is incorrect.", ErrorKind: UserMutationErrorKind.Validation);

        user.PasswordHash = PasswordHasher.HashPassword(user, newPassword);
        user.SecurityStamp = GenerateSecurityStamp();
        user.UpdatedUtc = DateTime.UtcNow;

        await db.SaveChangesAsync(cancellationToken);
        await auditLogs.WriteAsync(
            "UserPasswordChanged",
            actor: user.Username,
            details: $"Username={user.Username}",
            cancellationToken: cancellationToken);

        return new(true, User: user);
    }

    public async Task<UserMutationResult> UnlockAsync(Guid id, string actor, CancellationToken cancellationToken)
    {
        var user = await db.Users.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (user is null)
            return new(false, Error: "User not found.", ErrorKind: UserMutationErrorKind.NotFound);

        user.FailedLoginAttempts = 0;
        user.LockoutEndUtc = null;
        user.UpdatedUtc = DateTime.UtcNow;

        await db.SaveChangesAsync(cancellationToken);
        await auditLogs.WriteAsync(
            "UserUnlocked",
            actor: actor,
            details: $"Username={user.Username}",
            cancellationToken: cancellationToken);

        return new(true, User: user);
    }

    public async Task<UserMutationResult> DeleteAsync(Guid id, string actor, CancellationToken cancellationToken)
    {
        var user = await db.Users.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (user is null)
            return new(false, Error: "User not found.", ErrorKind: UserMutationErrorKind.NotFound);

        if (user.IsSystemManaged)
            return new(false, Error: "The environment-managed administrator account cannot be deleted.", ErrorKind: UserMutationErrorKind.Forbidden);

        if (string.Equals(user.Username, actor, StringComparison.OrdinalIgnoreCase))
            return new(false, Error: "You cannot delete your own active account.", ErrorKind: UserMutationErrorKind.Conflict);

        if (user.Role == UserRole.Admin && user.IsEnabled)
        {
            var otherEnabledAdmins = await db.Users.CountAsync(x => x.Id != id && x.Role == UserRole.Admin && x.IsEnabled, cancellationToken);
            if (otherEnabledAdmins == 0)
                return new(false, Error: "At least one enabled administrator account is required.", ErrorKind: UserMutationErrorKind.Conflict);
        }

        db.Users.Remove(user);
        await db.SaveChangesAsync(cancellationToken);
        await auditLogs.WriteAsync(
            "UserDeleted",
            actor: actor,
            details: $"Username={user.Username}; Role={user.Role}",
            cancellationToken: cancellationToken);

        return new(true, User: user);
    }

    private static bool IsValidUsername(string username)
    {
        if (username.Length is < 3 or > 64) return false;
        foreach (var ch in username)
        {
            if (!(char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_'))
                return false;
        }
        return true;
    }

    private static bool IsValidPassword(string? password, out string error)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinPasswordLength)
        {
            error = $"Password must be at least {MinPasswordLength} characters long.";
            return false;
        }

        if (password.Length > MaxPasswordLength)
        {
            error = $"Password must be {MaxPasswordLength} characters or fewer.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static string? NormalizeOptional(string? value, int maxLength)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }

    private static string GenerateSecurityStamp() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
}
