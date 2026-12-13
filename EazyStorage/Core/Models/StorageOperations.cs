namespace EazyStorage.Service.Core.Models;

public sealed class StorageOperationContext
{
    public string Actor { get; set; } = "system";
    public bool IsAdministrator { get; set; }
    public string? CorrelationId { get; set; }
    public string? ClientIpAddress { get; set; }
}

public sealed class StorageObjectProtectedException : InvalidOperationException
{
    public StorageObjectProtectedException()
        : base("This file is protected. An administrator must remove protection before it can be deleted or pruned.") { }

    public StorageObjectProtectedException(string message)
        : base(message) { }
}

public sealed class StorageContentHashMismatchException() : InvalidOperationException(
    "The provided Content-SHA256 hash did not match what was computed from the request body.");

public sealed class StorageProtectionConflictException(string message) : InvalidOperationException(message);

public sealed class StorageDiskSpaceException(string message, Exception? innerException = null) : IOException(message, innerException);

public readonly record struct CleanupResult(int ObjectsRemoved, int VersionsRemoved, long ReclaimedBytes)
{
    public static CleanupResult operator +(CleanupResult left, CleanupResult right) => new(
        left.ObjectsRemoved + right.ObjectsRemoved,
        left.VersionsRemoved + right.VersionsRemoved,
        left.ReclaimedBytes + right.ReclaimedBytes);
}

public sealed class StorageQuotaExceededException(long quotaBytes, long usedBytes) : InvalidOperationException(
    $"Bucket quota exceeded. Limit: {quotaBytes:N0} bytes; currently used: {usedBytes:N0} bytes, including recycled files and all versions.");

public sealed class StorageCleanupException(CleanupResult completed, Exception innerException)
    : IOException("Storage cleanup was interrupted; remaining work will be retried.", innerException)
{
    public CleanupResult Completed { get; } = completed;
}
