using EazyStorage.Service.Core.Models;

namespace EazyStorage.Service.Core.Interfaces;

public interface IObjectStorage
{
    Task<StoredFile> WriteAsync(string path, Stream content, CancellationToken cancellationToken);
    Task WriteMetadataAsync(string path, ObjectVersionStorageMetadata metadata, CancellationToken cancellationToken);
    Task<ObjectVersionStorageMetadata?> ReadMetadataAsync(string path, CancellationToken cancellationToken);
    Task MoveAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken);
    Task<Stream?> OpenReadAsync(string path, CancellationToken cancellationToken);
    Task<bool> ExistsAsync(string path, CancellationToken cancellationToken);
    Task DeleteAsync(string path, CancellationToken cancellationToken);
}

public sealed record StoredFile(long Length, string ETag, string Md5, bool IsEncrypted = false);
