using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using EazyStorage.Service.Core.Interfaces;
using EazyStorage.Service.Core.Models;
using Microsoft.Extensions.Options;

namespace EazyStorage.Service.Cluster;

public sealed record PeerPullRequest(
    string SourceNodeId,
    string SourceEndpoint,
    Guid BucketId,
    string PhysicalPath,
    string ExpectedSha256,
    ObjectVersionStorageMetadata? Metadata);

public sealed record PeerDeleteResponse(bool Existed);

public interface IClusterPeerClient
{
    Task<StoredFile> PutRawBlobAsync(
        string endpoint,
        string path,
        Stream rawStream,
        string? expectedSha256,
        CancellationToken cancellationToken);

    Task<Stream?> OpenContentReadAsync(
        string endpoint,
        string path,
        long? knownLength,
        CancellationToken cancellationToken);

    Task<Stream?> OpenRawReadAsync(
        string endpoint,
        string path,
        CancellationToken cancellationToken);

    Task<bool> ExistsAsync(string endpoint, string path, CancellationToken cancellationToken);

    Task WriteMetadataAsync(
        string endpoint,
        string path,
        ObjectVersionStorageMetadata metadata,
        CancellationToken cancellationToken);

    Task<PeerDeleteResponse?> DeleteBlobAsync(
        string endpoint,
        string path,
        bool deleteSidecar,
        CancellationToken cancellationToken);

    Task<bool> PullBlobAsync(
        string targetEndpoint,
        PeerPullRequest request,
        CancellationToken cancellationToken);
}

public sealed class HttpClusterPeerClient(
    IHttpClientFactory httpClientFactory,
    IOptions<ClusterOptions> options) : IClusterPeerClient
{
    public const string HttpClientName = "EazyClusterPeer";

    public async Task<StoredFile> PutRawBlobAsync(
        string endpoint,
        string path,
        Stream rawStream,
        string? expectedSha256,
        CancellationToken cancellationToken)
    {
        var uri = BuildUri(endpoint, "/internal/cluster/blobs/raw", ("path", path), ("expectedSha256", expectedSha256));
        using var request = CreateSignedRequest(HttpMethod.Put, uri);
        request.Content = new StreamContent(rawStream);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        using var response = await CreateClient().SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<StoredFile>(cancellationToken)
            ?? throw new InvalidDataException("Peer returned an empty StoredFile response.");
    }

    public async Task<Stream?> OpenContentReadAsync(
        string endpoint,
        string path,
        long? knownLength,
        CancellationToken cancellationToken)
    {
        var uri = BuildUri(endpoint, "/internal/cluster/blobs/content", ("path", path));
        if (knownLength is >= 0)
        {
            if (!await ExistsAsync(endpoint, path, cancellationToken))
                return null;
            return new RemoteSeekableBlobStream(
                () => CreateClient(),
                uri,
                options.Value.GetEffectiveNodeId(),
                RequireSecret(),
                knownLength.Value);
        }

        using var request = CreateSignedRequest(HttpMethod.Get, uri);
        var response = await CreateClient().SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            response.Dispose();
            return null;
        }
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStreamAsync(cancellationToken);
        return new HttpResponseOwningStream(response, body);
    }

    public async Task<Stream?> OpenRawReadAsync(string endpoint, string path, CancellationToken cancellationToken)
    {
        var uri = BuildUri(endpoint, "/internal/cluster/blobs/raw", ("path", path));
        using var request = CreateSignedRequest(HttpMethod.Get, uri);
        var response = await CreateClient().SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            response.Dispose();
            return null;
        }
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStreamAsync(cancellationToken);
        return new HttpResponseOwningStream(response, body);
    }

    public async Task<bool> ExistsAsync(string endpoint, string path, CancellationToken cancellationToken)
    {
        var uri = BuildUri(endpoint, "/internal/cluster/blobs/exists", ("path", path));
        using var request = CreateSignedRequest(HttpMethod.Head, uri);
        using var response = await CreateClient().SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound) return false;
        response.EnsureSuccessStatusCode();
        return true;
    }

    public async Task WriteMetadataAsync(
        string endpoint,
        string path,
        ObjectVersionStorageMetadata metadata,
        CancellationToken cancellationToken)
    {
        var uri = BuildUri(endpoint, "/internal/cluster/blobs/metadata", ("path", path));
        using var request = CreateSignedRequest(HttpMethod.Put, uri);
        request.Content = JsonContent.Create(metadata);
        using var response = await CreateClient().SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    public async Task<PeerDeleteResponse?> DeleteBlobAsync(
        string endpoint,
        string path,
        bool deleteSidecar,
        CancellationToken cancellationToken)
    {
        var uri = BuildUri(endpoint, "/internal/cluster/blobs", ("path", path), ("sidecar", deleteSidecar ? "true" : "false"));
        using var request = CreateSignedRequest(HttpMethod.Delete, uri);
        using var response = await CreateClient().SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<PeerDeleteResponse>(cancellationToken) ?? new PeerDeleteResponse(false);
    }

    public async Task<bool> PullBlobAsync(
        string targetEndpoint,
        PeerPullRequest pullRequest,
        CancellationToken cancellationToken)
    {
        var uri = BuildUri(targetEndpoint, "/internal/cluster/blobs/pull");
        using var request = CreateSignedRequest(HttpMethod.Post, uri);
        request.Content = JsonContent.Create(pullRequest);
        using var response = await CreateClient().SendAsync(request, cancellationToken);
        return response.IsSuccessStatusCode;
    }

    private HttpClient CreateClient() => httpClientFactory.CreateClient(HttpClientName);

    private HttpRequestMessage CreateSignedRequest(HttpMethod method, Uri uri)
    {
        var request = new HttpRequestMessage(method, uri);
        ClusterHmacAuthenticator.SignRequest(request, options.Value.GetEffectiveNodeId(), RequireSecret());
        return request;
    }

    private string RequireSecret() =>
        !string.IsNullOrWhiteSpace(options.Value.SharedSecret)
            ? options.Value.SharedSecret!
            : throw new InvalidOperationException("Cluster:SharedSecret must be configured for peer communication.");

    private static Uri BuildUri(string endpoint, string route, params (string Key, string? Value)[] query)
    {
        var baseUrl = endpoint.Trim().TrimEnd('/');
        var parts = query
            .Where(x => !string.IsNullOrWhiteSpace(x.Value))
            .Select(x => $"{Uri.EscapeDataString(x.Key)}={Uri.EscapeDataString(x.Value!)}");
        var qs = string.Join("&", parts);
        return new Uri(string.IsNullOrEmpty(qs) ? $"{baseUrl}{route}" : $"{baseUrl}{route}?{qs}");
    }

    private sealed class HttpResponseOwningStream(HttpResponseMessage response, Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) { inner.Dispose(); response.Dispose(); }
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync();
            response.Dispose();
            await base.DisposeAsync();
        }
    }
}
