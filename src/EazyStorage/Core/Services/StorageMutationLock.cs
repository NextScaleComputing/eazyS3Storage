using System.Collections.Concurrent;

namespace EazyStorage.Service.Core.Services;

public sealed class StorageMutationLock : IDisposable
{
    private readonly SemaphoreSlim globalSemaphore = new(1, 1);
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> bucketSemaphores = new();

    public async Task<IDisposable> AcquireAsync(CancellationToken cancellationToken)
    {
        await globalSemaphore.WaitAsync(cancellationToken);
        return new Lease(globalSemaphore);
    }

    public async Task<IDisposable> AcquireAsync(Guid bucketId, CancellationToken cancellationToken)
    {
        var semaphore = bucketSemaphores.GetOrAdd(bucketId, _ => new SemaphoreSlim(1, 1));
        await semaphore.WaitAsync(cancellationToken);
        return new Lease(semaphore);
    }

    public void Dispose()
    {
        globalSemaphore.Dispose();
        foreach (var semaphore in bucketSemaphores.Values)
            semaphore.Dispose();
        bucketSemaphores.Clear();
    }

    private sealed class Lease(SemaphoreSlim semaphore) : IDisposable
    {
        public void Dispose() => semaphore.Release();
    }
}
