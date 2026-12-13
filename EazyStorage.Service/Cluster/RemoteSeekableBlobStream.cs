using System.Net;
using System.Net.Http.Headers;

namespace EazyStorage.Service.Cluster;

public sealed class RemoteSeekableBlobStream(
    Func<HttpClient> clientFactory,
    Uri contentUri,
    string localNodeId,
    string sharedSecret,
    long length,
    int chunkSizeBytes = 256 * 1024) : Stream
{
    private readonly byte[] chunkBuffer = new byte[Math.Clamp(chunkSizeBytes, 16 * 1024, 4 * 1024 * 1024)];
    private long chunkStart = -1;
    private int chunkLength;
    private long position;
    private bool disposed;

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => length;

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
            SeekOrigin.End => length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };
        if (target < 0) throw new IOException("Attempted to seek before the beginning of the remote stream.");
        position = target;
        return position;
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (buffer.Length == 0 || position >= length) return 0;

        if (!IsPositionInCachedChunk())
            await FetchChunkAsync(position, cancellationToken);

        var offsetInChunk = (int)(position - chunkStart);
        var available = chunkLength - offsetInChunk;
        if (available <= 0) return 0;

        var toCopy = Math.Min(available, buffer.Length);
        chunkBuffer.AsSpan(offsetInChunk, toCopy).CopyTo(buffer.Span);
        position += toCopy;
        return toCopy;
    }

    private bool IsPositionInCachedChunk() =>
        chunkStart >= 0 && position >= chunkStart && position < chunkStart + chunkLength;

    private async Task FetchChunkAsync(long startOffset, CancellationToken cancellationToken)
    {
        var endOffset = Math.Min(length - 1, startOffset + chunkBuffer.Length - 1);
        using var request = new HttpRequestMessage(HttpMethod.Get, contentUri);
        request.Headers.Range = new RangeHeaderValue(startOffset, endOffset);
        ClusterHmacAuthenticator.SignRequest(request, localNodeId, sharedSecret);

        using var response = await clientFactory().SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode != HttpStatusCode.PartialContent && response.StatusCode != HttpStatusCode.OK)
            throw new IOException($"Remote peer read failed with HTTP {(int)response.StatusCode}.");

        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
        var expected = (int)(endOffset - startOffset + 1);
        var totalRead = 0;
        while (totalRead < expected)
        {
            var read = await body.ReadAsync(chunkBuffer.AsMemory(totalRead, expected - totalRead), cancellationToken);
            if (read == 0) break;
            totalRead += read;
        }

        chunkStart = startOffset;
        chunkLength = totalRead;
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        disposed = true;
        base.Dispose(disposing);
    }
}
