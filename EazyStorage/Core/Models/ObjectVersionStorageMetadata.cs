namespace EazyStorage.Service.Core.Models;

public sealed record ObjectVersionStorageMetadata(
    int SchemaVersion,
    string Bucket,
    string PhysicalFileName,
    string MetadataFileName,
    string ContentSha256,
    long ContentLength,
    IReadOnlyList<ObjectVersionRecoveryMetadata> ObjectVersions);

public sealed record ObjectVersionRecoveryMetadata(
    Guid ObjectVersionId,
    string StorageKey,
    string OriginalFileName,
    string ContentType,
    DateTime CreatedUtc,
    string? ContentDisposition = null,
    string? CacheControl = null,
    string? UserMetadataJson = null);
