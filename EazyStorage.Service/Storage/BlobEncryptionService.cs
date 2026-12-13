using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using EazyStorage.Service.Core.Interfaces;
using Microsoft.Extensions.Options;

namespace EazyStorage.Service.Storage;

public sealed class BlobEncryptionOptions
{
    public const string SectionName = "Storage:Encryption";

    public string? MasterKey { get; set; }

    public string[] PreviousMasterKeys { get; set; } = [];

    public int ChunkSizeBytes { get; set; } = 65_536;
}

public interface IBlobEncryptionService
{
    bool IsEnabled { get; }
    int ChunkSizeBytes { get; }
    Task<StoredFile> WriteEncryptedAsync(
        Stream plaintextSource,
        Stream destination,
        Func<Stream, ReadOnlyMemory<byte>, CancellationToken, Task> guardedWriteAsync,
        CancellationToken cancellationToken);
    Stream WrapForRead(Stream rawStream);
}

public sealed class BlobEncryptionService : IBlobEncryptionService
{
    internal static readonly byte[] Magic = "EZSE"u8.ToArray();
    internal const byte FormatVersion = 1;
    internal const int HeaderSize = 92;
    internal const int NonceSize = 12;
    internal const int TagSize = 16;
    internal const int KeySize = 32;

    private readonly byte[]? primaryKey;
    private readonly List<byte[]> decryptionKeys = [];
    private readonly int chunkSizeBytes;

    public BlobEncryptionService(IOptions<BlobEncryptionOptions> options)
    {
        var value = options.Value;
        chunkSizeBytes = Math.Clamp(value.ChunkSizeBytes <= 0 ? 65_536 : value.ChunkSizeBytes, 4096, 1024 * 1024);

        if (!string.IsNullOrWhiteSpace(value.MasterKey))
        {
            primaryKey = DeriveMasterKey(value.MasterKey);
            decryptionKeys.Add(primaryKey);
        }

        if (value.PreviousMasterKeys is not null)
        {
            foreach (var previous in value.PreviousMasterKeys)
            {
                if (!string.IsNullOrWhiteSpace(previous))
                    decryptionKeys.Add(DeriveMasterKey(previous));
            }
        }
    }

    public bool IsEnabled => primaryKey is not null;
    public int ChunkSizeBytes => chunkSizeBytes;

    public async Task<StoredFile> WriteEncryptedAsync(
        Stream plaintextSource,
        Stream destination,
        Func<Stream, ReadOnlyMemory<byte>, CancellationToken, Task> guardedWriteAsync,
        CancellationToken cancellationToken)
    {
        if (primaryKey is null)
            throw new InvalidOperationException("Blob encryption is not enabled.");

        var dek = RandomNumberGenerator.GetBytes(KeySize);
        var wrapNonce = RandomNumberGenerator.GetBytes(NonceSize);
        var wrappedDek = new byte[KeySize];
        var wrapTag = new byte[TagSize];
        var baseNonce = RandomNumberGenerator.GetBytes(NonceSize);

        using (var wrapAes = new AesGcm(primaryKey, TagSize))
        {
            wrapAes.Encrypt(wrapNonce, dek, wrappedDek, wrapTag, Magic);
        }

        // Write placeholder header so chunks start at HeaderSize
        var header = new byte[HeaderSize];
        await guardedWriteAsync(destination, header, cancellationToken);

        using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        using var dataAes = new AesGcm(dek, TagSize);

        var plainBuffer = new byte[chunkSizeBytes];
        var cipherBuffer = new byte[chunkSizeBytes + TagSize];
        var chunkNonce = new byte[NonceSize];
        var aad = new byte[8];
        long totalLength = 0;
        long chunkIndex = 0;

        while (true)
        {
            var chunkLen = await ReadFullChunkAsync(plaintextSource, plainBuffer, cancellationToken);
            if (chunkLen == 0) break;

            sha256.AppendData(plainBuffer, 0, chunkLen);
            md5.AppendData(plainBuffer, 0, chunkLen);
            totalLength += chunkLen;

            ComputeChunkNonce(baseNonce, chunkIndex, chunkNonce);
            BinaryPrimitives.WriteInt64LittleEndian(aad, chunkIndex);
            dataAes.Encrypt(
                chunkNonce,
                plainBuffer.AsSpan(0, chunkLen),
                cipherBuffer.AsSpan(0, chunkLen),
                cipherBuffer.AsSpan(chunkLen, TagSize),
                aad);

            await guardedWriteAsync(destination, cipherBuffer.AsMemory(0, chunkLen + TagSize), cancellationToken);
            chunkIndex++;
        }

        // Write final header with exact PlaintextLength
        Magic.CopyTo(header, 0);
        header[4] = FormatVersion;
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8, 4), chunkSizeBytes);
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(12, 8), totalLength);
        wrapNonce.CopyTo(header, 20);
        wrappedDek.CopyTo(header, 32);
        wrapTag.CopyTo(header, 64);
        baseNonce.CopyTo(header, 80);

        destination.Seek(0, SeekOrigin.Begin);
        await destination.WriteAsync(header, cancellationToken);
        await destination.FlushAsync(cancellationToken);

        CryptographicOperations.ZeroMemory(dek);

        var etag = Convert.ToHexString(sha256.GetHashAndReset()).ToLowerInvariant();
        var md5Hash = Convert.ToHexString(md5.GetHashAndReset()).ToLowerInvariant();
        return new StoredFile(totalLength, etag, md5Hash, IsEncrypted: true);
    }

    public Stream WrapForRead(Stream rawStream)
    {
        if (!rawStream.CanSeek || rawStream.Length < HeaderSize)
            return rawStream;

        var magic = new byte[4];
        var read = rawStream.Read(magic, 0, 4);
        rawStream.Seek(0, SeekOrigin.Begin);
        if (read < 4 || !magic.AsSpan().SequenceEqual(Magic))
            return rawStream;

        if (decryptionKeys.Count == 0)
            throw new CryptographicException("Encrypted blob encountered but no Storage:Encryption:MasterKey is configured.");

        var header = new byte[HeaderSize];
        rawStream.ReadExactly(header);
        if (header[4] != FormatVersion)
            throw new CryptographicException($"Unsupported encrypted blob format version {header[4]}.");

        var chunkSize = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8, 4));
        var plaintextLength = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(12, 8));
        if (chunkSize < 4096 || chunkSize > 4 * 1024 * 1024 || plaintextLength < 0)
            throw new CryptographicException("Encrypted blob header is corrupted.");

        var wrapNonce = header.AsSpan(20, NonceSize);
        var wrappedDek = header.AsSpan(32, KeySize);
        var wrapTag = header.AsSpan(64, TagSize);
        var baseNonce = header[80..92];

        var dek = UnwrapDek(wrapNonce, wrappedDek, wrapTag);
        return new EncryptedChunkReadStream(rawStream, dek, baseNonce, chunkSize, plaintextLength);
    }

    private byte[] UnwrapDek(ReadOnlySpan<byte> wrapNonce, ReadOnlySpan<byte> wrappedDek, ReadOnlySpan<byte> wrapTag)
    {
        var dek = new byte[KeySize];
        foreach (var candidateKey in decryptionKeys)
        {
            try
            {
                using var wrapAes = new AesGcm(candidateKey, TagSize);
                wrapAes.Decrypt(wrapNonce, wrappedDek, wrapTag, dek, Magic);
                return dek;
            }
            catch (AuthenticationTagMismatchException)
            {
                // Try next previous master key
            }
        }

        throw new CryptographicException("Unable to decrypt blob DEK with any configured master key.");
    }

    internal static void ComputeChunkNonce(ReadOnlySpan<byte> baseNonce, long chunkIndex, Span<byte> destination)
    {
        baseNonce.CopyTo(destination);
        Span<byte> indexBytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(indexBytes, chunkIndex);
        for (var i = 0; i < 8; i++)
            destination[4 + i] ^= indexBytes[i];
    }

    private static async Task<int> ReadFullChunkAsync(Stream source, byte[] buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await source.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), cancellationToken);
            if (read == 0) break;
            offset += read;
        }
        return offset;
    }

    private static byte[] DeriveMasterKey(string configured)
    {
        var trimmed = configured.Trim();
        if (trimmed.Length == 64)
        {
            try { return Convert.FromHexString(trimmed); } catch (FormatException) { }
        }

        try
        {
            var decoded = Convert.FromBase64String(trimmed);
            if (decoded.Length == KeySize) return decoded;
        }
        catch (FormatException) { }

        return HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            Encoding.UTF8.GetBytes(trimmed),
            KeySize,
            salt: "EazyStorage.SSE.MasterKey.v1"u8.ToArray(),
            info: "AES-256-GCM-KeyWrap"u8.ToArray());
    }

    private sealed class EncryptedChunkReadStream : Stream
    {
        private readonly Stream inner;
        private readonly byte[] dek;
        private readonly byte[] baseNonce;
        private readonly AesGcm aes;
        private readonly int chunkSize;
        private readonly long plaintextLength;
        private readonly byte[] cachedPlaintext;
        private readonly byte[] cipherBuffer;
        private long cachedChunkIndex = -1;
        private int cachedChunkLength;
        private long position;
        private bool disposed;

        public EncryptedChunkReadStream(Stream inner, byte[] dek, byte[] baseNonce, int chunkSize, long plaintextLength)
        {
            this.inner = inner;
            this.dek = dek;
            this.baseNonce = baseNonce;
            aes = new AesGcm(dek, TagSize);
            this.chunkSize = chunkSize;
            this.plaintextLength = plaintextLength;
            cachedPlaintext = new byte[chunkSize];
            cipherBuffer = new byte[chunkSize + TagSize];
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => plaintextLength;

        public override long Position
        {
            get => position;
            set => Seek(value, SeekOrigin.Begin);
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var target = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => position + offset,
                SeekOrigin.End => plaintextLength + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin))
            };
            if (target < 0) throw new IOException("Attempted to seek before the beginning of the stream.");
            position = target;
            return position;
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (buffer.Length == 0 || position >= plaintextLength) return 0;

            var totalCopied = 0;
            while (totalCopied < buffer.Length && position < plaintextLength)
            {
                var chunkIndex = position / chunkSize;
                var offsetInChunk = (int)(position % chunkSize);
                if (cachedChunkIndex != chunkIndex)
                    LoadChunk(chunkIndex);

                var available = cachedChunkLength - offsetInChunk;
                if (available <= 0) break;

                var toCopy = Math.Min(available, buffer.Length - totalCopied);
                cachedPlaintext.AsSpan(offsetInChunk, toCopy).CopyTo(buffer.Slice(totalCopied, toCopy));
                position += toCopy;
                totalCopied += toCopy;
            }

            return totalCopied;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (buffer.Length == 0 || position >= plaintextLength) return 0;

            var totalCopied = 0;
            while (totalCopied < buffer.Length && position < plaintextLength)
            {
                var chunkIndex = position / chunkSize;
                var offsetInChunk = (int)(position % chunkSize);
                if (cachedChunkIndex != chunkIndex)
                    await LoadChunkAsync(chunkIndex, cancellationToken);

                var available = cachedChunkLength - offsetInChunk;
                if (available <= 0) break;

                var toCopy = Math.Min(available, buffer.Length - totalCopied);
                cachedPlaintext.AsSpan(offsetInChunk, toCopy).CopyTo(buffer.Span.Slice(totalCopied, toCopy));
                position += toCopy;
                totalCopied += toCopy;
            }

            return totalCopied;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        private void LoadChunk(long chunkIndex)
        {
            var expectedPlainLen = (int)Math.Min(chunkSize, plaintextLength - chunkIndex * chunkSize);
            var diskOffset = HeaderSize + chunkIndex * (chunkSize + TagSize);
            inner.Seek(diskOffset, SeekOrigin.Begin);
            inner.ReadExactly(cipherBuffer, 0, expectedPlainLen + TagSize);
            DecryptLoadedChunk(chunkIndex, expectedPlainLen);
        }

        private async ValueTask LoadChunkAsync(long chunkIndex, CancellationToken cancellationToken)
        {
            var expectedPlainLen = (int)Math.Min(chunkSize, plaintextLength - chunkIndex * chunkSize);
            var diskOffset = HeaderSize + chunkIndex * (chunkSize + TagSize);
            inner.Seek(diskOffset, SeekOrigin.Begin);
            await inner.ReadExactlyAsync(cipherBuffer.AsMemory(0, expectedPlainLen + TagSize), cancellationToken);
            DecryptLoadedChunk(chunkIndex, expectedPlainLen);
        }

        private void DecryptLoadedChunk(long chunkIndex, int expectedPlainLen)
        {
            Span<byte> nonce = stackalloc byte[NonceSize];
            Span<byte> aad = stackalloc byte[8];
            ComputeChunkNonce(baseNonce, chunkIndex, nonce);
            BinaryPrimitives.WriteInt64LittleEndian(aad, chunkIndex);
            aes.Decrypt(
                nonce,
                cipherBuffer.AsSpan(0, expectedPlainLen),
                cipherBuffer.AsSpan(expectedPlainLen, TagSize),
                cachedPlaintext.AsSpan(0, expectedPlainLen),
                aad);
            cachedChunkIndex = chunkIndex;
            cachedChunkLength = expectedPlainLen;
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (!disposed)
            {
                disposed = true;
                if (disposing)
                {
                    aes.Dispose();
                    inner.Dispose();
                    CryptographicOperations.ZeroMemory(dek);
                    CryptographicOperations.ZeroMemory(cachedPlaintext);
                }
            }
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            if (!disposed)
            {
                disposed = true;
                aes.Dispose();
                await inner.DisposeAsync();
                CryptographicOperations.ZeroMemory(dek);
                CryptographicOperations.ZeroMemory(cachedPlaintext);
            }
            await base.DisposeAsync();
        }
    }
}
