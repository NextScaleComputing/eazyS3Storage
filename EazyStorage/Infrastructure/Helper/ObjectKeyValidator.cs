using System.Linq;

namespace EazyStorage.Infrastructure.Helper;

public static class ObjectKeyValidator
{
    public static bool IsValid(string key) =>
        !string.IsNullOrWhiteSpace(key) &&
        !key.StartsWith('/') &&
        !key.Contains('\\') &&
        !key.Split('/').Any(part => part is "" or "." or "..");
}
