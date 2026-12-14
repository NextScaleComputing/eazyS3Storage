using EazyStorage.Service.Core.Interfaces;
using EazyStorage.Service.Core.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EazyStorage.Service.Cluster;

[ApiController]
[AllowAnonymous]
[ClusterPeerAuthorize]
[Route("internal/cluster/blobs")]
public sealed class InternalClusterBlobController(
    IObjectStorage localStorage,
    IClusterPeerClient peerClient) : ControllerBase
{
    [HttpPut("raw")]
    public async Task<IActionResult> PutRaw(
        [FromQuery] string path,
        [FromQuery] string? expectedSha256,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path)) return BadRequest(new { error = "Path is required." });

        try
        {
            var stored = localStorage is IRawObjectStorage rawStorage
                ? await rawStorage.WriteRawAndVerifyAsync(path, Request.Body, expectedSha256, cancellationToken)
                : await WriteViaStandardStorageAsync(path, Request.Body, expectedSha256, cancellationToken);
            return Ok(stored);
        }
        catch (StorageContentHashMismatchException)
        {
            return BadRequest(new { error = "SHA-256 verification failed." });
        }
        catch (StorageDiskSpaceException ex)
        {
            return StatusCode(StatusCodes.Status507InsufficientStorage, new { error = ex.Message });
        }
    }

    [HttpGet("content")]
    public async Task<IActionResult> GetContent([FromQuery] string path, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path)) return BadRequest();
        var stream = await localStorage.OpenReadAsync(path, cancellationToken);
        return stream is null
            ? NotFound()
            : File(stream, "application/octet-stream", enableRangeProcessing: true);
    }

    [HttpGet("raw")]
    public async Task<IActionResult> GetRaw([FromQuery] string path, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path)) return BadRequest();
        var stream = localStorage is IRawObjectStorage rawStorage
            ? await rawStorage.OpenRawReadAsync(path, cancellationToken)
            : await localStorage.OpenReadAsync(path, cancellationToken);
        return stream is null
            ? NotFound()
            : File(stream, "application/octet-stream", enableRangeProcessing: true);
    }

    [HttpHead("exists")]
    public async Task<IActionResult> Exists([FromQuery] string path, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path)) return BadRequest();
        return await localStorage.ExistsAsync(path, cancellationToken) ? Ok() : NotFound();
    }

    [HttpPut("metadata")]
    public async Task<IActionResult> PutMetadata(
        [FromQuery] string path,
        [FromBody] ObjectVersionStorageMetadata metadata,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path)) return BadRequest();
        await localStorage.WriteMetadataAsync(path, metadata, cancellationToken);
        return Ok();
    }

    [HttpDelete]
    public async Task<IActionResult> Delete(
        [FromQuery] string path,
        [FromQuery] bool sidecar = true,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path)) return BadRequest();
        var existed = await localStorage.ExistsAsync(path, cancellationToken);
        if (sidecar) await localStorage.DeleteAsync(path + ".mt", cancellationToken);
        await localStorage.DeleteAsync(path, cancellationToken);
        return Ok(new PeerDeleteResponse(existed));
    }

    [HttpPost("pull")]
    public async Task<IActionResult> PullFromPeer(
        [FromBody] PeerPullRequest pullRequest,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(pullRequest.SourceEndpoint) || string.IsNullOrWhiteSpace(pullRequest.PhysicalPath))
            return BadRequest(new { error = "SourceEndpoint and PhysicalPath are required." });

        await using var sourceStream = await peerClient.OpenRawReadAsync(pullRequest.SourceEndpoint, pullRequest.PhysicalPath, cancellationToken);
        if (sourceStream is null)
            return NotFound(new { error = "Source blob not found on peer." });

        try
        {
            var stored = localStorage is IRawObjectStorage rawStorage
                ? await rawStorage.WriteRawAndVerifyAsync(pullRequest.PhysicalPath, sourceStream, pullRequest.ExpectedSha256, cancellationToken)
                : await WriteViaStandardStorageAsync(pullRequest.PhysicalPath, sourceStream, pullRequest.ExpectedSha256, cancellationToken);

            if (pullRequest.Metadata is not null)
                await localStorage.WriteMetadataAsync(pullRequest.PhysicalPath, pullRequest.Metadata, cancellationToken);

            return Ok(stored);
        }
        catch (StorageContentHashMismatchException)
        {
            return UnprocessableEntity(new { error = "Pulled blob failed SHA-256 verification." });
        }
        catch (StorageDiskSpaceException ex)
        {
            return StatusCode(StatusCodes.Status507InsufficientStorage, new { error = ex.Message });
        }
    }

    private async Task<StoredFile> WriteViaStandardStorageAsync(
        string path,
        Stream content,
        string? expectedSha256,
        CancellationToken cancellationToken)
    {
        var tempPath = path + ".tmp-" + Guid.NewGuid().ToString("N");
        var stored = await localStorage.WriteAsync(tempPath, content, cancellationToken);
        try
        {
            if (!string.IsNullOrWhiteSpace(expectedSha256)
                && !string.Equals(stored.ETag, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                throw new StorageContentHashMismatchException();
            }
            await localStorage.MoveAsync(tempPath, path, cancellationToken);
            return stored;
        }
        catch
        {
            await localStorage.DeleteAsync(tempPath, CancellationToken.None);
            throw;
        }
    }
}
