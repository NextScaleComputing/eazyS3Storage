using System.Security.Cryptography;
using System.Text.Json;
using EazyStorage.Service.Core.Interfaces;
using EazyStorage.Service.Core.Models;
using EazyStorage.Service.Storage;

namespace EazyStorage.Service.Infrastructure.Repositories;

public class LocalObjectStorage : IObjectStorage, IRawObjectStorage
{
    private static readonly JsonSerializerOptions MetadataSerializerOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly string _rootPath;
    private readonly DiskSpaceGuard _disk;
    private readonly IBlobEncryptionService? _encryption;

    public LocalObjectStorage(IWebHostEnvironment environment, DiskSpaceGuard disk, IBlobEncryptionService? encryption = null)
    {
        _disk = disk;
        _encryption = encryption;
        _rootPath = Path.Combine(environment.ContentRootPath, "data");
        Directory.CreateDirectory(_rootPath);
    }

    public async Task<StoredFile> WriteAsync(
        string path,
        Stream content,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(content);

        var filePath = GetSafePath(path);
        _disk.EnsureAvailable(content.CanSeek ? Math.Max(0, content.Length - content.Position) : 0);
        var directory = Path.GetDirectoryName(filePath);
        if (directory is not null)
        {
            Directory.CreateDirectory(directory);
        }

        try
        {
            await using var output = new FileStream(
                filePath,
                FileMode.Create,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 64 * 1024,
                options: FileOptions.Asynchronous | FileOptions.SequentialScan);

            if (_encryption?.IsEnabled == true)
            {
                return await _encryption.WriteEncryptedAsync(
                    content,
                    output,
                    (stream, data, token) => _disk.WriteAsync(stream, data, token).AsTask(),
                    cancellationToken);
            }

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
            var buffer = new byte[64 * 1024];
            long length = 0;
            int bytesRead;

            while ((bytesRead = await content.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0)
            {
                await _disk.WriteAsync(output, buffer.AsMemory(0, bytesRead), cancellationToken);
                hash.AppendData(buffer, 0, bytesRead);
                md5.AppendData(buffer, 0, bytesRead);
                length += bytesRead;
            }

            await output.FlushAsync(cancellationToken);
            var etag = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            var md5Hash = Convert.ToHexString(md5.GetHashAndReset()).ToLowerInvariant();
            return new StoredFile(length, etag, md5Hash);
        }
        catch
        {
            if (File.Exists(filePath)) File.Delete(filePath);
            throw;
        }
    }

    public async Task WriteMetadataAsync(
        string path,
        ObjectVersionStorageMetadata metadata,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(metadata);

        var metadataPath = GetSafePath(path + ".mt");
        var directory = Path.GetDirectoryName(metadataPath);
        if (directory is not null)
        {
            Directory.CreateDirectory(directory);
        }

        var temporaryPath = metadataPath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            _disk.EnsureAvailable(0);
            await using (var output = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 64 * 1024,
                options: FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                using var guarded = new DiskGuardedWriteStream(output, _disk);
                await JsonSerializer.SerializeAsync(guarded, metadata, MetadataSerializerOptions, cancellationToken);
                await output.FlushAsync(cancellationToken);
            }

            File.Move(temporaryPath, metadataPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    public async Task<ObjectVersionStorageMetadata?> ReadMetadataAsync(string path, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var metadataPath = GetSafePath(path + ".mt");
        if (!File.Exists(metadataPath))
        {
            return null;
        }

        await using var input = new FileStream(
            metadataPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 64 * 1024,
            options: FileOptions.Asynchronous | FileOptions.SequentialScan);
        return await JsonSerializer.DeserializeAsync<ObjectVersionStorageMetadata>(input, MetadataSerializerOptions, cancellationToken)
            ?? throw new InvalidDataException($"Object version metadata file '{path}.mt' is empty.");
    }

    public Task MoveAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var sourceFilePath = GetSafePath(sourcePath);
        var destinationFilePath = GetSafePath(destinationPath);
        var directory = Path.GetDirectoryName(destinationFilePath);
        if (directory is not null)
        {
            Directory.CreateDirectory(directory);
        }

        try
        {
            File.Move(sourceFilePath, destinationFilePath);
        }
        catch (IOException) when (File.Exists(destinationFilePath))
        {
            File.Delete(sourceFilePath);
        }

        return Task.CompletedTask;
    }

    public Task<Stream?> OpenReadAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var filePath = GetSafePath(path);
        if (!File.Exists(filePath))
        {
            return Task.FromResult<Stream?>(null);
        }

        Stream stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 64 * 1024,
            options: FileOptions.Asynchronous | FileOptions.SequentialScan);
        try
        {
            if (_encryption is not null)
                stream = _encryption.WrapForRead(stream);
            return Task.FromResult<Stream?>(stream);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    public Task<Stream?> OpenRawReadAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var filePath = GetSafePath(path);
        if (!File.Exists(filePath)) return Task.FromResult<Stream?>(null);
        return Task.FromResult<Stream?>(OpenFileReadStream(filePath));
    }

    public async Task<StoredFile> WriteRawAndVerifyAsync(
        string path,
        Stream rawContent,
        string? expectedSha256,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(rawContent);

        var filePath = GetSafePath(path);
        var tempPath = filePath + ".raw-" + Guid.NewGuid().ToString("N");
        _disk.EnsureAvailable(rawContent.CanSeek ? Math.Max(0, rawContent.Length - rawContent.Position) : 0);
        EnsureParentDirectory(tempPath);

        try
        {
            await CopyToDiskGuardedAsync(rawContent, tempPath, cancellationToken);
            var verified = await VerifyStoredFileAsync(tempPath, cancellationToken);
            if (!string.IsNullOrWhiteSpace(expectedSha256)
                && !string.Equals(verified.ETag, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                throw new StorageContentHashMismatchException();
            }

            MoveOrDeduplicate(tempPath, filePath);
            return verified;
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    private async Task CopyToDiskGuardedAsync(Stream source, string targetPath, CancellationToken cancellationToken)
    {
        await using var output = new FileStream(
            targetPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 64 * 1024,
            options: FileOptions.Asynchronous | FileOptions.SequentialScan);
        var buffer = new byte[64 * 1024];
        int bytesRead;
        while ((bytesRead = await source.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0)
            await _disk.WriteAsync(output, buffer.AsMemory(0, bytesRead), cancellationToken);
        await output.FlushAsync(cancellationToken);
    }

    private async Task<StoredFile> VerifyStoredFileAsync(string filePath, CancellationToken cancellationToken)
    {
        await using var rawStream = OpenFileReadStream(filePath);
        var isEncrypted = IsEncryptedHeader(rawStream);
        Stream readable = _encryption is not null ? _encryption.WrapForRead(rawStream) : rawStream;
        try
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
            var buffer = new byte[64 * 1024];
            long length = 0;
            int read;
            while ((read = await readable.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0)
            {
                sha.AppendData(buffer, 0, read);
                md5.AppendData(buffer, 0, read);
                length += read;
            }
            return new StoredFile(
                length,
                Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant(),
                Convert.ToHexString(md5.GetHashAndReset()).ToLowerInvariant(),
                isEncrypted);
        }
        finally
        {
            if (!ReferenceEquals(readable, rawStream))
                await readable.DisposeAsync();
        }
    }

    private static bool IsEncryptedHeader(Stream rawStream)
    {
        if (!rawStream.CanSeek || rawStream.Length < BlobEncryptionService.HeaderSize) return false;
        Span<byte> magic = stackalloc byte[4];
        var read = rawStream.Read(magic);
        rawStream.Seek(0, SeekOrigin.Begin);
        return read == 4 && magic.SequenceEqual(BlobEncryptionService.Magic);
    }

    private static void EnsureParentDirectory(string fullPath)
    {
        var directory = Path.GetDirectoryName(fullPath);
        if (directory is not null) Directory.CreateDirectory(directory);
    }

    private static void MoveOrDeduplicate(string sourceFilePath, string destinationFilePath)
    {
        try { File.Move(sourceFilePath, destinationFilePath); }
        catch (IOException) when (File.Exists(destinationFilePath)) { File.Delete(sourceFilePath); }
    }

    private static FileStream OpenFileReadStream(string filePath) =>
        new(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 64 * 1024,
            options: FileOptions.Asynchronous | FileOptions.SequentialScan);

    public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(File.Exists(GetSafePath(path)));
    }

    public Task DeleteAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var filePath = GetSafePath(path);
        if (File.Exists(filePath))
        {
            File.Delete(filePath);
        }

        return Task.CompletedTask;
    }

    private string GetSafePath(string relativePath)
    {
        var normalizedRelativePath = relativePath
            .Replace('/', Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar);
        var fullPath = Path.GetFullPath(Path.Combine(_rootPath, normalizedRelativePath));
        var rootPath = Path.GetFullPath(_rootPath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        if (!fullPath.StartsWith(rootPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The storage path is outside the local storage root.", nameof(relativePath));
        }

        return fullPath;
    }
}
