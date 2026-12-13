using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using EazyStorage.Infrastructure.Data;
using EazyStorage.Infrastructure.Entities;
using EazyStorage.Service.Operations;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Authentication;

public sealed record ApiKeyBucketGrantInput(Guid BucketId, ApiKeyPermission Permission);

public sealed record CreateApiKeyInput(
    string Name,
    string? Description,
    bool AllBuckets,
    ApiKeyPermission GlobalPermission,
    IReadOnlyList<ApiKeyBucketGrantInput> BucketGrants,
    DateTime? ExpiresUtc);

public sealed record UpdateApiKeyInput(
    string Name,
    string? Description,
    bool AllBuckets,
    ApiKeyPermission GlobalPermission,
    IReadOnlyList<ApiKeyBucketGrantInput> BucketGrants,
    DateTime? ExpiresUtc);

public enum ApiKeyMutationErrorKind
{
    None,
    NotFound,
    Validation,
    Conflict,
    Forbidden
}

public sealed record ApiKeyMutationResult(
    bool Succeeded,
    ApiKey? ApiKey = null,
    string? PlaintextSecret = null,
    string? Error = null,
    ApiKeyMutationErrorKind ErrorKind = ApiKeyMutationErrorKind.None);

public sealed record ResolvedS3ApiKey(
    ApiKey? ApiKey,
    IReadOnlyList<string> ActiveSecrets,
    string? ErrorCode = null,
    string? ErrorMessage = null);

public enum ApiKeyLifecycleStatus
{
    Active,
    Suspended,
    Expired,
    Revoked
}

public interface IApiKeyService
{
    Task<ApiKey> SyncSystemDefaultKeyAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<ApiKey>> ListAsync(CancellationToken cancellationToken);
    Task<ApiKey?> GetByIdAsync(Guid id, CancellationToken cancellationToken);
    Task<ApiKeyMutationResult> CreateAsync(CreateApiKeyInput input, string actor, CancellationToken cancellationToken);
    Task<ApiKeyMutationResult> UpdateAsync(Guid id, UpdateApiKeyInput input, string actor, CancellationToken cancellationToken);
    Task<ApiKeyMutationResult> SuspendAsync(Guid id, string actor, CancellationToken cancellationToken);
    Task<ApiKeyMutationResult> ResumeAsync(Guid id, string actor, CancellationToken cancellationToken);
    Task<ApiKeyMutationResult> RotateSecretAsync(Guid id, int graceHours, string actor, CancellationToken cancellationToken);
    Task<ApiKeyMutationResult> ClearPreviousSecretAsync(Guid id, string actor, CancellationToken cancellationToken);
    Task<ApiKeyMutationResult> RevokeAsync(Guid id, string? reason, string actor, CancellationToken cancellationToken);
    Task<ApiKeyMutationResult> DeleteAsync(Guid id, string actor, CancellationToken cancellationToken);
    Task<ResolvedS3ApiKey> ResolveForS3Async(string accessKey, CancellationToken cancellationToken);
    bool HasBucketAccess(ApiKey apiKey, string bucketName, ApiKeyPermission requiredPermission);
    bool CanCreateBuckets(ApiKey apiKey);
    Task RecordUsageAsync(Guid apiKeyId, CancellationToken cancellationToken);
}

public sealed class ApiKeyService(
    StorageDbContext db,
    IDataProtectionProvider dataProtectionProvider,
    IConfiguration configuration,
    IAuditLogWriter auditLogs,
    ILogger<ApiKeyService> logger) : IApiKeyService
{
    public const int MaxGraceHours = 720; // 30 days
    private const string ProtectorPurpose = "EazyStorage.ApiKeys.Secret.v1";
    private const string AccessKeyAlphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    private const string SecretAlphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
    private static readonly TimeSpan LastUsedThrottle = TimeSpan.FromMinutes(1);
    private static readonly ConcurrentDictionary<Guid, DateTime> LastUsedCache = new();

    private readonly IDataProtector protector = dataProtectionProvider.CreateProtector(ProtectorPurpose);

    public static ApiKeyLifecycleStatus GetStatus(ApiKey key, DateTime? utcNow = null)
    {
        var now = utcNow ?? DateTime.UtcNow;
        if (key.RevokedUtc is not null) return ApiKeyLifecycleStatus.Revoked;
        if (key.IsSuspended) return ApiKeyLifecycleStatus.Suspended;
        if (key.ExpiresUtc is { } expires && expires <= now) return ApiKeyLifecycleStatus.Expired;
        return ApiKeyLifecycleStatus.Active;
    }

    public static bool HasActiveGraceSecret(ApiKey key, DateTime? utcNow = null) =>
        !string.IsNullOrEmpty(key.PreviousSecretCiphertext)
        && key.PreviousSecretExpiresUtc is { } expires
        && expires > (utcNow ?? DateTime.UtcNow);

    public async Task<ApiKey> SyncSystemDefaultKeyAsync(CancellationToken cancellationToken)
    {
        var accessKey = AdminCredentialValidator.GetDefaultS3AccessKey(configuration);
        var secretKey = AdminCredentialValidator.GetDefaultS3SecretKey(configuration);
        if (string.IsNullOrWhiteSpace(accessKey) || accessKey.Length > 128)
            throw new InvalidOperationException("Configured default S3 access key must be between 1 and 128 characters.");
        if (string.IsNullOrWhiteSpace(secretKey) || secretKey.Length > 2048)
            throw new InvalidOperationException("Configured default S3 secret key must be between 1 and 2048 characters.");

        var now = DateTime.UtcNow;
        var expectedHash = HashSecret(secretKey);

        var otherManaged = await db.ApiKeys
            .Where(x => x.IsSystemManaged && x.AccessKey != accessKey)
            .ToListAsync(cancellationToken);

        foreach (var oldKey in otherManaged)
        {
            oldKey.IsSystemManaged = false;
            oldKey.RevokedUtc ??= now;
            oldKey.RevokedReason ??= "Replaced by updated environment default API key.";
            oldKey.PreviousSecretHash = null;
            oldKey.PreviousSecretCiphertext = null;
            oldKey.PreviousSecretExpiresUtc = null;
            oldKey.UpdatedUtc = now;
        }

        var existing = await db.ApiKeys
            .Include(x => x.BucketPermissions)
            .SingleOrDefaultAsync(x => x.AccessKey == accessKey, cancellationToken);

        if (existing is null)
        {
            var created = new ApiKey
            {
                Id = Guid.NewGuid(),
                Name = "Default Environment Key",
                Description = "System-managed default S3 API key synced from environment configuration with all-bucket permissions.",
                AccessKey = accessKey,
                SecretHash = expectedHash,
                SecretCiphertext = protector.Protect(secretKey),
                AllBuckets = true,
                GlobalPermission = ApiKeyPermission.FullAccess,
                IsSystemManaged = true,
                IsSuspended = false,
                CreatedBy = "system",
                CreatedUtc = now,
                UpdatedUtc = now
            };
            db.ApiKeys.Add(created);
            await db.SaveChangesAsync(cancellationToken);
            logger.LogInformation("Created environment-managed default S3 API key.");
            return created;
        }

        var secretMatches = string.Equals(existing.SecretHash, expectedHash, StringComparison.Ordinal)
            && TryUnprotectSecret(existing.SecretCiphertext, out var currentPlain)
            && AdminCredentialValidator.FixedTimeEquals(currentPlain!, secretKey);

        existing.IsSystemManaged = true;
        existing.AllBuckets = true;
        existing.GlobalPermission = ApiKeyPermission.FullAccess;
        existing.IsSuspended = false;
        existing.ExpiresUtc = null;
        existing.RevokedUtc = null;
        existing.RevokedReason = null;
        existing.PreviousSecretHash = null;
        existing.PreviousSecretCiphertext = null;
        existing.PreviousSecretExpiresUtc = null;
        if (string.IsNullOrWhiteSpace(existing.Name))
            existing.Name = "Default Environment Key";

        if (!secretMatches)
        {
            existing.SecretHash = expectedHash;
            existing.SecretCiphertext = protector.Protect(secretKey);
            existing.LastRotatedUtc = now;
            existing.UpdatedUtc = now;
            logger.LogInformation("Synchronized environment-managed default S3 API key secret from configuration.");
        }
        else if (db.Entry(existing).State == EntityState.Modified || otherManaged.Count > 0)
        {
            existing.UpdatedUtc = now;
        }

        await db.SaveChangesAsync(cancellationToken);
        return existing;
    }

    public async Task<IReadOnlyList<ApiKey>> ListAsync(CancellationToken cancellationToken) =>
        await db.ApiKeys
            .AsNoTracking()
            .Include(x => x.BucketPermissions)
            .ThenInclude(x => x.Bucket)
            .OrderByDescending(x => x.IsSystemManaged)
            .ThenByDescending(x => x.CreatedUtc)
            .ToListAsync(cancellationToken);

    public Task<ApiKey?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        db.ApiKeys
            .AsNoTracking()
            .Include(x => x.BucketPermissions)
            .ThenInclude(x => x.Bucket)
            .SingleOrDefaultAsync(x => x.Id == id, cancellationToken);

    public async Task<ApiKeyMutationResult> CreateAsync(CreateApiKeyInput input, string actor, CancellationToken cancellationToken)
    {
        var validationError = await ValidateScopeAndMetadataAsync(
            input.Name,
            input.AllBuckets,
            input.GlobalPermission,
            input.BucketGrants,
            input.ExpiresUtc,
            cancellationToken);
        if (validationError is not null)
            return new(false, Error: validationError, ErrorKind: ApiKeyMutationErrorKind.Validation);

        var now = DateTime.UtcNow;
        var accessKey = await GenerateUniqueAccessKeyAsync(cancellationToken);
        var secret = GenerateRandomToken(SecretAlphabet, 40);

        var entity = new ApiKey
        {
            Id = Guid.NewGuid(),
            Name = input.Name.Trim(),
            Description = NormalizeOptional(input.Description, 500),
            AccessKey = accessKey,
            SecretHash = HashSecret(secret),
            SecretCiphertext = protector.Protect(secret),
            AllBuckets = input.AllBuckets,
            GlobalPermission = input.AllBuckets ? input.GlobalPermission : ApiKeyPermission.ReadOnly,
            IsSystemManaged = false,
            IsSuspended = false,
            ExpiresUtc = NormalizeUtc(input.ExpiresUtc),
            CreatedBy = NormalizeOptional(actor, 64),
            CreatedUtc = now,
            UpdatedUtc = now
        };

        if (!input.AllBuckets)
        {
            foreach (var grant in DeduplicateGrants(input.BucketGrants))
            {
                entity.BucketPermissions.Add(new ApiKeyBucketPermission
                {
                    Id = Guid.NewGuid(),
                    ApiKeyId = entity.Id,
                    BucketId = grant.BucketId,
                    Permission = grant.Permission
                });
            }
        }

        db.ApiKeys.Add(entity);
        await db.SaveChangesAsync(cancellationToken);
        await auditLogs.WriteAsync(
            "ApiKeyCreated",
            actor: actor,
            details: $"Name={entity.Name}; AccessKey={entity.AccessKey}; AllBuckets={entity.AllBuckets}; GlobalPermission={entity.GlobalPermission}; BucketGrants={entity.BucketPermissions.Count}; ExpiresUtc={entity.ExpiresUtc?.ToString("O") ?? "Never"}",
            cancellationToken: cancellationToken);

        var loaded = await GetByIdAsync(entity.Id, cancellationToken);
        return new(true, ApiKey: loaded ?? entity, PlaintextSecret: secret);
    }

    public async Task<ApiKeyMutationResult> UpdateAsync(Guid id, UpdateApiKeyInput input, string actor, CancellationToken cancellationToken)
    {
        var entity = await db.ApiKeys
            .Include(x => x.BucketPermissions)
            .SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (entity is null)
            return new(false, Error: "API key not found.", ErrorKind: ApiKeyMutationErrorKind.NotFound);

        if (entity.IsSystemManaged)
            return new(false, Error: "The environment-managed default API key cannot be modified.", ErrorKind: ApiKeyMutationErrorKind.Forbidden);

        if (entity.RevokedUtc is not null)
            return new(false, Error: "Revoked API keys cannot be modified.", ErrorKind: ApiKeyMutationErrorKind.Conflict);

        var validationError = await ValidateScopeAndMetadataAsync(
            input.Name,
            input.AllBuckets,
            input.GlobalPermission,
            input.BucketGrants,
            input.ExpiresUtc,
            cancellationToken);
        if (validationError is not null)
            return new(false, Error: validationError, ErrorKind: ApiKeyMutationErrorKind.Validation);

        entity.Name = input.Name.Trim();
        entity.Description = NormalizeOptional(input.Description, 500);
        entity.AllBuckets = input.AllBuckets;
        entity.GlobalPermission = input.AllBuckets ? input.GlobalPermission : ApiKeyPermission.ReadOnly;
        entity.ExpiresUtc = NormalizeUtc(input.ExpiresUtc);
        entity.UpdatedUtc = DateTime.UtcNow;

        db.ApiKeyBucketPermissions.RemoveRange(entity.BucketPermissions);
        entity.BucketPermissions.Clear();

        if (!input.AllBuckets)
        {
            foreach (var grant in DeduplicateGrants(input.BucketGrants))
            {
                db.ApiKeyBucketPermissions.Add(new ApiKeyBucketPermission
                {
                    Id = Guid.NewGuid(),
                    ApiKeyId = entity.Id,
                    BucketId = grant.BucketId,
                    Permission = grant.Permission
                });
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        await auditLogs.WriteAsync(
            "ApiKeyUpdated",
            actor: actor,
            details: $"Name={entity.Name}; AccessKey={entity.AccessKey}; AllBuckets={entity.AllBuckets}; GlobalPermission={entity.GlobalPermission}; ExpiresUtc={entity.ExpiresUtc?.ToString("O") ?? "Never"}",
            cancellationToken: cancellationToken);

        var loaded = await GetByIdAsync(entity.Id, cancellationToken);
        return new(true, ApiKey: loaded ?? entity);
    }

    public async Task<ApiKeyMutationResult> SuspendAsync(Guid id, string actor, CancellationToken cancellationToken)
    {
        var entity = await db.ApiKeys.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (entity is null)
            return new(false, Error: "API key not found.", ErrorKind: ApiKeyMutationErrorKind.NotFound);

        if (entity.IsSystemManaged)
            return new(false, Error: "The environment-managed default API key cannot be suspended.", ErrorKind: ApiKeyMutationErrorKind.Forbidden);

        if (entity.RevokedUtc is not null)
            return new(false, Error: "Revoked API keys cannot be suspended.", ErrorKind: ApiKeyMutationErrorKind.Conflict);

        entity.IsSuspended = true;
        entity.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        await auditLogs.WriteAsync(
            "ApiKeySuspended",
            actor: actor,
            details: $"Name={entity.Name}; AccessKey={entity.AccessKey}",
            cancellationToken: cancellationToken);

        return new(true, ApiKey: await GetByIdAsync(entity.Id, cancellationToken));
    }

    public async Task<ApiKeyMutationResult> ResumeAsync(Guid id, string actor, CancellationToken cancellationToken)
    {
        var entity = await db.ApiKeys.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (entity is null)
            return new(false, Error: "API key not found.", ErrorKind: ApiKeyMutationErrorKind.NotFound);

        if (entity.IsSystemManaged)
            return new(false, Error: "The environment-managed default API key is always active.", ErrorKind: ApiKeyMutationErrorKind.Forbidden);

        if (entity.RevokedUtc is not null)
            return new(false, Error: "Revoked API keys cannot be resumed.", ErrorKind: ApiKeyMutationErrorKind.Conflict);

        entity.IsSuspended = false;
        entity.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        await auditLogs.WriteAsync(
            "ApiKeyResumed",
            actor: actor,
            details: $"Name={entity.Name}; AccessKey={entity.AccessKey}",
            cancellationToken: cancellationToken);

        return new(true, ApiKey: await GetByIdAsync(entity.Id, cancellationToken));
    }

    public async Task<ApiKeyMutationResult> RotateSecretAsync(Guid id, int graceHours, string actor, CancellationToken cancellationToken)
    {
        if (graceHours is < 0 or > MaxGraceHours)
            return new(false, Error: $"Grace period must be between 0 and {MaxGraceHours} hours.", ErrorKind: ApiKeyMutationErrorKind.Validation);

        var entity = await db.ApiKeys.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (entity is null)
            return new(false, Error: "API key not found.", ErrorKind: ApiKeyMutationErrorKind.NotFound);

        if (entity.IsSystemManaged)
            return new(false, Error: "The environment-managed default API key is rotated via environment configuration.", ErrorKind: ApiKeyMutationErrorKind.Forbidden);

        if (entity.RevokedUtc is not null)
            return new(false, Error: "Revoked API keys cannot be rotated.", ErrorKind: ApiKeyMutationErrorKind.Conflict);

        var now = DateTime.UtcNow;
        var newSecret = GenerateRandomToken(SecretAlphabet, 40);

        if (graceHours > 0)
        {
            entity.PreviousSecretHash = entity.SecretHash;
            entity.PreviousSecretCiphertext = entity.SecretCiphertext;
            entity.PreviousSecretExpiresUtc = now.AddHours(graceHours);
        }
        else
        {
            entity.PreviousSecretHash = null;
            entity.PreviousSecretCiphertext = null;
            entity.PreviousSecretExpiresUtc = null;
        }

        entity.SecretHash = HashSecret(newSecret);
        entity.SecretCiphertext = protector.Protect(newSecret);
        entity.LastRotatedUtc = now;
        entity.UpdatedUtc = now;

        await db.SaveChangesAsync(cancellationToken);
        await auditLogs.WriteAsync(
            "ApiKeyRotated",
            actor: actor,
            details: $"Name={entity.Name}; AccessKey={entity.AccessKey}; GraceHours={graceHours}",
            cancellationToken: cancellationToken);

        return new(true, ApiKey: await GetByIdAsync(entity.Id, cancellationToken), PlaintextSecret: newSecret);
    }

    public async Task<ApiKeyMutationResult> ClearPreviousSecretAsync(Guid id, string actor, CancellationToken cancellationToken)
    {
        var entity = await db.ApiKeys.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (entity is null)
            return new(false, Error: "API key not found.", ErrorKind: ApiKeyMutationErrorKind.NotFound);

        if (entity.IsSystemManaged)
            return new(false, Error: "The environment-managed default API key cannot be modified.", ErrorKind: ApiKeyMutationErrorKind.Forbidden);

        entity.PreviousSecretHash = null;
        entity.PreviousSecretCiphertext = null;
        entity.PreviousSecretExpiresUtc = null;
        entity.UpdatedUtc = DateTime.UtcNow;

        await db.SaveChangesAsync(cancellationToken);
        await auditLogs.WriteAsync(
            "ApiKeyGraceCleared",
            actor: actor,
            details: $"Name={entity.Name}; AccessKey={entity.AccessKey}",
            cancellationToken: cancellationToken);

        return new(true, ApiKey: await GetByIdAsync(entity.Id, cancellationToken));
    }

    public async Task<ApiKeyMutationResult> RevokeAsync(Guid id, string? reason, string actor, CancellationToken cancellationToken)
    {
        var entity = await db.ApiKeys.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (entity is null)
            return new(false, Error: "API key not found.", ErrorKind: ApiKeyMutationErrorKind.NotFound);

        if (entity.IsSystemManaged)
            return new(false, Error: "The environment-managed default API key cannot be revoked.", ErrorKind: ApiKeyMutationErrorKind.Forbidden);

        if (entity.RevokedUtc is not null)
            return new(true, ApiKey: await GetByIdAsync(entity.Id, cancellationToken));

        var now = DateTime.UtcNow;
        entity.RevokedUtc = now;
        entity.RevokedReason = NormalizeOptional(reason, 256);
        entity.IsSuspended = false;
        entity.PreviousSecretHash = null;
        entity.PreviousSecretCiphertext = null;
        entity.PreviousSecretExpiresUtc = null;
        entity.UpdatedUtc = now;

        await db.SaveChangesAsync(cancellationToken);
        await auditLogs.WriteAsync(
            "ApiKeyRevoked",
            actor: actor,
            details: $"Name={entity.Name}; AccessKey={entity.AccessKey}; Reason={entity.RevokedReason ?? "(none)"}",
            cancellationToken: cancellationToken);

        return new(true, ApiKey: await GetByIdAsync(entity.Id, cancellationToken));
    }

    public async Task<ApiKeyMutationResult> DeleteAsync(Guid id, string actor, CancellationToken cancellationToken)
    {
        var entity = await db.ApiKeys.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (entity is null)
            return new(false, Error: "API key not found.", ErrorKind: ApiKeyMutationErrorKind.NotFound);

        if (entity.IsSystemManaged)
            return new(false, Error: "The environment-managed default API key cannot be deleted.", ErrorKind: ApiKeyMutationErrorKind.Forbidden);

        if (entity.RevokedUtc is null)
            return new(false, Error: "API key must be revoked before it can be deleted.", ErrorKind: ApiKeyMutationErrorKind.Conflict);

        db.ApiKeys.Remove(entity);
        await db.SaveChangesAsync(cancellationToken);
        LastUsedCache.TryRemove(entity.Id, out _);

        await auditLogs.WriteAsync(
            "ApiKeyDeleted",
            actor: actor,
            details: $"Name={entity.Name}; AccessKey={entity.AccessKey}",
            cancellationToken: cancellationToken);

        return new(true, ApiKey: entity);
    }

    public async Task<ResolvedS3ApiKey> ResolveForS3Async(string accessKey, CancellationToken cancellationToken)
    {
        var normalized = accessKey?.Trim() ?? string.Empty;
        if (normalized.Length is 0 or > 128)
            return new(null, Array.Empty<string>(), "InvalidAccessKeyId", "The AWS access key does not exist.");

        var entity = await db.ApiKeys
            .AsNoTracking()
            .Include(x => x.BucketPermissions)
            .ThenInclude(x => x.Bucket)
            .SingleOrDefaultAsync(x => x.AccessKey == normalized, cancellationToken);

        if (entity is null)
            return new(null, Array.Empty<string>(), "InvalidAccessKeyId", "The AWS access key does not exist.");

        var now = DateTime.UtcNow;
        if (entity.RevokedUtc is not null)
            return new(null, Array.Empty<string>(), "AccessDenied", "The specified API key has been revoked.");

        if (entity.IsSuspended)
            return new(null, Array.Empty<string>(), "AccessDenied", "The specified API key is suspended.");

        if (entity.ExpiresUtc is { } expires && expires <= now)
            return new(null, Array.Empty<string>(), "AccessDenied", "The specified API key has expired.");

        var secrets = new List<string>(2);
        if (TryUnprotectSecret(entity.SecretCiphertext, out var primary) && !string.IsNullOrEmpty(primary))
            secrets.Add(primary);

        if (HasActiveGraceSecret(entity, now)
            && TryUnprotectSecret(entity.PreviousSecretCiphertext, out var previous)
            && !string.IsNullOrEmpty(previous))
        {
            secrets.Add(previous);
        }

        if (secrets.Count == 0)
            return new(null, Array.Empty<string>(), "InternalError", "The API key secret could not be decrypted.");

        return new(entity, secrets);
    }

    public bool HasBucketAccess(ApiKey apiKey, string bucketName, ApiKeyPermission requiredPermission)
    {
        if (apiKey.AllBuckets)
            return apiKey.GlobalPermission >= requiredPermission;

        if (requiredPermission == ApiKeyPermission.FullAccess)
            return false;

        var grant = apiKey.BucketPermissions.FirstOrDefault(x =>
            x.Bucket is not null && string.Equals(x.Bucket.Name, bucketName, StringComparison.Ordinal));
        return grant is not null && grant.Permission >= requiredPermission;
    }

    public bool CanCreateBuckets(ApiKey apiKey) =>
        apiKey.AllBuckets && apiKey.GlobalPermission == ApiKeyPermission.FullAccess;

    public async Task RecordUsageAsync(Guid apiKeyId, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        if (LastUsedCache.TryGetValue(apiKeyId, out var lastRecorded) && now - lastRecorded < LastUsedThrottle)
            return;

        LastUsedCache[apiKeyId] = now;
        try
        {
            await db.ApiKeys
                .Where(x => x.Id == apiKeyId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.LastUsedUtc, now), cancellationToken);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Failed to update LastUsedUtc for API key {ApiKeyId}.", apiKeyId);
        }
    }

    private async Task<string?> ValidateScopeAndMetadataAsync(
        string? name,
        bool allBuckets,
        ApiKeyPermission globalPermission,
        IReadOnlyList<ApiKeyBucketGrantInput> bucketGrants,
        DateTime? expiresUtc,
        CancellationToken cancellationToken)
    {
        var trimmedName = name?.Trim() ?? string.Empty;
        if (trimmedName.Length is 0 or > 128)
            return "API key name must be between 1 and 128 characters.";

        if (expiresUtc is { } expires && NormalizeUtc(expires) <= DateTime.UtcNow)
            return "Expiration date must be in the future.";

        if (allBuckets)
        {
            if (!Enum.IsDefined(globalPermission))
                return "Invalid global permission.";
            return null;
        }

        var grants = DeduplicateGrants(bucketGrants);
        if (grants.Count == 0)
            return "Select All Buckets or assign at least one bucket permission.";

        if (grants.Any(x => x.Permission is not (ApiKeyPermission.ReadOnly or ApiKeyPermission.ReadWrite)))
            return "Per-bucket permissions must be ReadOnly or ReadWrite.";

        var requestedIds = grants.Select(x => x.BucketId).Distinct().ToList();
        var existingCount = await db.Buckets.CountAsync(x => requestedIds.Contains(x.Id), cancellationToken);
        if (existingCount != requestedIds.Count)
            return "One or more selected buckets do not exist.";

        return null;
    }

    private static List<ApiKeyBucketGrantInput> DeduplicateGrants(IReadOnlyList<ApiKeyBucketGrantInput>? grants)
    {
        if (grants is null || grants.Count == 0) return [];
        return grants
            .GroupBy(x => x.BucketId)
            .Select(group => new ApiKeyBucketGrantInput(group.Key, group.Max(x => x.Permission)))
            .ToList();
    }

    private async Task<string> GenerateUniqueAccessKeyAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var candidate = "EZS" + GenerateRandomToken(AccessKeyAlphabet, 20);
            if (!await db.ApiKeys.AnyAsync(x => x.AccessKey == candidate, cancellationToken))
                return candidate;
        }

        throw new InvalidOperationException("Failed to generate a unique API access key.");
    }

    private static string GenerateRandomToken(string alphabet, int length)
    {
        var result = new char[length];
        for (var i = 0; i < length; i++)
            result[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
        return new string(result);
    }

    private bool TryUnprotectSecret(string? ciphertext, out string? plaintext)
    {
        if (string.IsNullOrEmpty(ciphertext))
        {
            plaintext = null;
            return false;
        }

        try
        {
            plaintext = protector.Unprotect(ciphertext);
            return true;
        }
        catch (CryptographicException)
        {
            plaintext = null;
            return false;
        }
    }

    private static string HashSecret(string secret) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

    private static DateTime? NormalizeUtc(DateTime? value) => value switch
    {
        null => null,
        { Kind: DateTimeKind.Utc } utc => utc,
        { Kind: DateTimeKind.Local } local => local.ToUniversalTime(),
        var unspecified => DateTime.SpecifyKind(unspecified.Value, DateTimeKind.Utc)
    };

    private static string? NormalizeOptional(string? value, int maxLength)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }
}
