using System.Text;
using System.Text.Json;

namespace EazyStorage.Service.Core.Models;

public sealed record ObjectHttpMetadata
{
    public string? ContentDisposition { get; init; }
    public string? CacheControl { get; init; }
    public IReadOnlyDictionary<string, string> UserMetadata { get; init; } = new Dictionary<string, string>();

    public void Validate()
    {
        if (!Safe(ContentDisposition) || !Safe(CacheControl) || (ContentDisposition?.Length ?? 0) > 2048 || (CacheControl?.Length ?? 0) > 2048)
            throw new ArgumentException("Object headers must be header-safe and at most 2048 characters.");
        var size = 0;
        foreach (var (key, value) in UserMetadata)
        {
            if (string.IsNullOrEmpty(key) || key.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_') || !Safe(value))
                throw new ArgumentException("Object metadata contains an invalid header name or value.");
            size += Encoding.UTF8.GetByteCount(key) + Encoding.UTF8.GetByteCount(value);
        }
        if (size > 2048) throw new ArgumentException("User metadata must not exceed 2048 UTF-8 bytes.");
    }

    public string ToJson() => JsonSerializer.Serialize(UserMetadata.ToDictionary(x => x.Key.ToLowerInvariant(), x => x.Value));
    public static ObjectHttpMetadata From(string? json, string? disposition, string? cache) => new()
    {
        ContentDisposition = disposition, CacheControl = cache,
        UserMetadata = json is null ? new Dictionary<string, string>() : JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new()
    };
    private static bool Safe(string? value) => value is null || value.All(c => c >= 32 && c != 127);
}
