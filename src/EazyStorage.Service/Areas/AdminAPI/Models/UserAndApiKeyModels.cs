using System.ComponentModel.DataAnnotations;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Authentication;

namespace EazyStorage.Service.Areas.AdminAPI.Models;

public sealed class CreateUserApiRequest
{
    [Required, StringLength(64, MinimumLength = 3)]
    public string Username { get; set; } = string.Empty;

    [Required, StringLength(2048, MinimumLength = 8)]
    public string Password { get; set; } = string.Empty;

    [Required]
    public string Role { get; set; } = RoleNames.Viewer;

    [StringLength(128)]
    public string? DisplayName { get; set; }

    public bool IsEnabled { get; set; } = true;
}

public sealed class UpdateUserApiRequest
{
    [StringLength(128)]
    public string? DisplayName { get; set; }

    [Required]
    public string Role { get; set; } = RoleNames.Viewer;

    public bool IsEnabled { get; set; } = true;
}

public sealed class ResetUserPasswordApiRequest
{
    [Required, StringLength(2048, MinimumLength = 8)]
    public string NewPassword { get; set; } = string.Empty;
}

public sealed record UserApiResponse(
    Guid Id,
    string Username,
    string? DisplayName,
    string Role,
    bool IsEnabled,
    bool IsSystemManaged,
    int FailedLoginAttempts,
    DateTime? LockoutEndUtc,
    DateTime CreatedUtc,
    DateTime UpdatedUtc,
    DateTime? LastLoginUtc)
{
    public static UserApiResponse From(User user) => new(
        user.Id,
        user.Username,
        user.DisplayName,
        RoleNames.ToRoleName(user.Role),
        user.IsEnabled,
        user.IsSystemManaged,
        user.FailedLoginAttempts,
        user.LockoutEndUtc,
        user.CreatedUtc,
        user.UpdatedUtc,
        user.LastLoginUtc);
}

public sealed class ApiKeyBucketGrantModel
{
    [Required]
    public Guid BucketId { get; set; }

    [Required]
    public string Permission { get; set; } = nameof(ApiKeyPermission.ReadOnly);
}

public sealed class CreateApiKeyApiRequest
{
    [Required, StringLength(128, MinimumLength = 1)]
    public string Name { get; set; } = string.Empty;

    [StringLength(500)]
    public string? Description { get; set; }

    public bool AllBuckets { get; set; }

    public string GlobalPermission { get; set; } = nameof(ApiKeyPermission.ReadOnly);

    public List<ApiKeyBucketGrantModel> BucketGrants { get; set; } = [];

    public DateTime? ExpiresUtc { get; set; }
}

public sealed class UpdateApiKeyApiRequest
{
    [Required, StringLength(128, MinimumLength = 1)]
    public string Name { get; set; } = string.Empty;

    [StringLength(500)]
    public string? Description { get; set; }

    public bool AllBuckets { get; set; }

    public string GlobalPermission { get; set; } = nameof(ApiKeyPermission.ReadOnly);

    public List<ApiKeyBucketGrantModel> BucketGrants { get; set; } = [];

    public DateTime? ExpiresUtc { get; set; }
}

public sealed class RotateApiKeyApiRequest
{
    [Range(0, ApiKeyService.MaxGraceHours)]
    public int GraceHours { get; set; } = 24;
}

public sealed class RevokeApiKeyApiRequest
{
    [StringLength(256)]
    public string? Reason { get; set; }
}

public sealed record ApiKeyBucketGrantResponse(Guid BucketId, string BucketName, string Permission);

public sealed record ApiKeyApiResponse(
    Guid Id,
    string Name,
    string? Description,
    string AccessKey,
    string Status,
    bool AllBuckets,
    string GlobalPermission,
    IReadOnlyList<ApiKeyBucketGrantResponse> BucketGrants,
    bool IsSystemManaged,
    bool IsSuspended,
    bool HasActiveGraceSecret,
    DateTime? PreviousSecretExpiresUtc,
    DateTime? ExpiresUtc,
    DateTime? RevokedUtc,
    string? RevokedReason,
    string? CreatedBy,
    DateTime CreatedUtc,
    DateTime UpdatedUtc,
    DateTime? LastUsedUtc,
    DateTime? LastRotatedUtc)
{
    public static ApiKeyApiResponse From(ApiKey key) => new(
        key.Id,
        key.Name,
        key.Description,
        key.AccessKey,
        ApiKeyService.GetStatus(key).ToString(),
        key.AllBuckets,
        key.GlobalPermission.ToString(),
        key.BucketPermissions
            .OrderBy(x => x.Bucket?.Name, StringComparer.Ordinal)
            .Select(x => new ApiKeyBucketGrantResponse(x.BucketId, x.Bucket?.Name ?? string.Empty, x.Permission.ToString()))
            .ToList(),
        key.IsSystemManaged,
        key.IsSuspended,
        ApiKeyService.HasActiveGraceSecret(key),
        key.PreviousSecretExpiresUtc,
        key.ExpiresUtc,
        key.RevokedUtc,
        key.RevokedReason,
        key.CreatedBy,
        key.CreatedUtc,
        key.UpdatedUtc,
        key.LastUsedUtc,
        key.LastRotatedUtc);
}

public sealed record ApiKeySecretApiResponse(ApiKeyApiResponse ApiKey, string SecretKey);
