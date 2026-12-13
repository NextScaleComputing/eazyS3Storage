using System.Security.Cryptography;
using EazyStorage.Service.Core.Interfaces;
using EazyStorage.Service.Core.Models;

namespace EazyStorage.Tests;

internal sealed class MemoryObjectStorage : IObjectStorage
{
    public Dictionary<string, byte[]> Files { get; } = [];
    public Dictionary<string, ObjectVersionStorageMetadata> Metadata { get; } = [];
    public string? FailDeletePath { get; set; }
    public int? BlobDeletesBeforeFailure { get; set; }

    public async Task<StoredFile> WriteAsync(string path, Stream content, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        var bytes = buffer.ToArray();
        Files[path] = bytes;
        return new StoredFile(bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
            Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant());
    }

    public Task WriteMetadataAsync(string path, ObjectVersionStorageMetadata metadata, CancellationToken cancellationToken)
    {
        Metadata[path] = metadata;
        return Task.CompletedTask;
    }

    public Task<ObjectVersionStorageMetadata?> ReadMetadataAsync(string path, CancellationToken cancellationToken) =>
        Task.FromResult(Metadata.GetValueOrDefault(path));

    public Task MoveAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken)
    {
        Files.TryAdd(destinationPath, Files[sourcePath]);
        Files.Remove(sourcePath);
        return Task.CompletedTask;
    }

    public Task<Stream?> OpenReadAsync(string path, CancellationToken cancellationToken) =>
        Task.FromResult(Files.TryGetValue(path, out var bytes) ? (Stream?)new MemoryStream(bytes) : null);

    public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken) => Task.FromResult(Files.ContainsKey(path));

    public Task DeleteAsync(string path, CancellationToken cancellationToken)
    {
        if (path == FailDeletePath) throw new IOException("Simulated storage failure.");
        if (Files.ContainsKey(path) && !path.Replace('\\', '/').Contains("/.tmp/", StringComparison.Ordinal)
            && BlobDeletesBeforeFailure.HasValue)
        {
            if (BlobDeletesBeforeFailure == 0) throw new IOException("Simulated interrupted purge.");
            BlobDeletesBeforeFailure--;
        }
        if (path.EndsWith(".mt", StringComparison.Ordinal)) Metadata.Remove(path[..^3]);
        else Files.Remove(path);
        return Task.CompletedTask;
    }
}
