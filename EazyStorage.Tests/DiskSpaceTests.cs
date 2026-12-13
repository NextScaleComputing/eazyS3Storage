using EazyStorage.Service.Configuration;
using EazyStorage.Service.Core.Models;
using EazyStorage.Service.Infrastructure.Repositories;
using EazyStorage.Service.Storage;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using Xunit;

namespace EazyStorage.Tests;

public sealed class DiskSpaceTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "eazystorage-disk-test-" + Guid.NewGuid().ToString("N"));
    private readonly FakeVolume volume = new();
    private readonly DiskSpaceGuard guard;
    private readonly LocalObjectStorage storage;

    public DiskSpaceTests()
    {
        guard = new(volume, Options.Create(new DiskSpaceOptions { MinimumFreeBytes = 100, WarningFreePercent = 10 }));
        storage = new(new TestEnvironment(root), guard);
    }

    [Fact]
    public async Task KnownLengthUploadIsRejectedBeforeCreatingFile()
    {
        volume.Available = 110;
        await Assert.ThrowsAsync<StorageDiskSpaceException>(() => storage.WriteAsync("test", new MemoryStream(new byte[11]), default));
        Assert.Empty(Directory.GetFiles(Path.Combine(root, "data"), "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task UnknownLengthUploadRechecksChunksAndRemovesPartialFile()
    {
        volume.OnRead = count => count <= 2 ? 200000 : 101;
        using var content = new UnknownLengthStream(new byte[128 * 1024]);
        await Assert.ThrowsAsync<StorageDiskSpaceException>(() => storage.WriteAsync("test", content, default));
        Assert.Empty(Directory.GetFiles(Path.Combine(root, "data"), "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task CancellationRemovesPartialFile()
    {
        using var cancellation = new CancellationTokenSource();
        using var content = new CancellingStream(cancellation);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => storage.WriteAsync("test", content, cancellation.Token));
        Assert.Empty(Directory.GetFiles(Path.Combine(root, "data"), "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task MetadataRejectionPreservesExistingSidecarAndRemovesTemp()
    {
        var metadata = new ObjectVersionStorageMetadata(1, "bucket", "blob", "blob.mt", "hash", 0, []);
        await storage.WriteMetadataAsync("blob", metadata, default);
        var original = await File.ReadAllTextAsync(Path.Combine(root, "data", "blob.mt"));
        volume.Available = 101;
        await Assert.ThrowsAsync<StorageDiskSpaceException>(() => storage.WriteMetadataAsync("blob", metadata with { Bucket = "changed" }, default));
        Assert.Equal(original, await File.ReadAllTextAsync(Path.Combine(root, "data", "blob.mt")));
        Assert.Single(Directory.GetFiles(Path.Combine(root, "data")));
    }

    [Fact]
    public async Task ConcurrentWritersRecheckCapacityAfterEachAllocation()
    {
        volume.Available = 110;
        using var first = new AllocatingStream(volume);
        using var second = new AllocatingStream(volume);
        async Task<bool> Write(Stream output)
        {
            try { await guard.WriteAsync(output, new byte[6], default); return true; }
            catch (StorageDiskSpaceException) { return false; }
        }
        var result = await Task.WhenAll(Task.Run(() => Write(first)), Task.Run(() => Write(second)));
        Assert.Single(result.Where(x => x));
        Assert.Equal(104, volume.Available);
    }

    [Fact]
    public void StatusReportsWarningCriticalAndUnavailable()
    {
        volume.Available = 500;
        Assert.Equal("Warning", guard.GetStatus().State);
        volume.Available = 100;
        Assert.Equal("Critical", guard.GetStatus().State);
        volume.Fail = true;
        Assert.Equal("Unavailable", guard.GetStatus().State);
        Assert.Throws<StorageDiskSpaceException>(() => guard.EnsureAvailable(0));
    }

    [Fact]
    public async Task SuccessfulWritesRemainReadableAndVolumeDetectionWorks()
    {
        var bytes = new byte[] { 1, 2, 3 };
        var result = await storage.WriteAsync("nested/test", new MemoryStream(bytes), default);
        Assert.Equal(3, result.Length);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(root, "data", "nested", "test")));
        var actual = new StorageVolumeReader(new TestEnvironment(root)).Read();
        Assert.True(actual.TotalBytes > 0);
        Assert.True(actual.AvailableBytes >= 0);
    }

    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }

    private sealed class FakeVolume : IStorageVolumeReader
    {
        public long Available = 1000000;
        public bool Fail;
        public Func<int, long>? OnRead;
        private int reads;
        public StorageVolumeCapacity Read()
        {
            if (Fail) throw new IOException("Injected capacity failure");
            return new("test-volume", 10000, OnRead?.Invoke(Interlocked.Increment(ref reads)) ?? Available);
        }
    }

    private class UnknownLengthStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }

    private sealed class CancellingStream(CancellationTokenSource source) : UnknownLengthStream(new byte[128 * 1024])
    {
        private int reads;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (++reads == 2) source.Cancel();
            return base.ReadAsync(buffer, cancellationToken);
        }
    }

    private sealed class AllocatingStream(FakeVolume volume) : MemoryStream
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Interlocked.Add(ref volume.Available, -buffer.Length);
            return base.WriteAsync(buffer, cancellationToken);
        }
    }

    private sealed class TestEnvironment(string root) : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "EazyStorage.Tests";
        public string EnvironmentName { get; set; } = "Testing";
        public string ContentRootPath { get; set; } = root;
        public string WebRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }
}
