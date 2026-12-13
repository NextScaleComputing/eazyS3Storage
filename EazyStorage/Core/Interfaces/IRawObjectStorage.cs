namespace EazyStorage.Service.Core.Interfaces;

public interface IRawObjectStorage
{
    Task<Stream?> OpenRawReadAsync(string path, CancellationToken cancellationToken);

    Task<StoredFile> WriteRawAndVerifyAsync(
        string path,
        Stream rawContent,
        string? expectedSha256,
        CancellationToken cancellationToken);
}
