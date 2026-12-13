using System.Text.Json;

namespace EazyStorage.Service.Areas.S3API;

public sealed record BucketCorsRule(
    string[] AllowedOrigins,
    string[] AllowedMethods,
    string[]? AllowedHeaders = null,
    string[]? ExposeHeaders = null,
    int? MaxAgeSeconds = null);

public static class BucketCorsEvaluator
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false
    };

    private static readonly HashSet<string> ValidMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        "GET", "HEAD", "PUT", "POST", "DELETE"
    };

    public static IReadOnlyList<BucketCorsRule> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<BucketCorsRule>();
        try
        {
            return JsonSerializer.Deserialize<List<BucketCorsRule>>(json, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            return Array.Empty<BucketCorsRule>();
        }
    }

    public static string? SerializeAndValidate(IReadOnlyList<BucketCorsRule>? rules, out string? error)
    {
        error = null;
        if (rules is null || rules.Count == 0) return null;
        if (rules.Count > 100)
        {
            error = "A bucket can have at most 100 CORS rules.";
            return null;
        }

        foreach (var rule in rules)
        {
            if (rule.AllowedOrigins is null || rule.AllowedOrigins.Length == 0 || rule.AllowedOrigins.Any(string.IsNullOrWhiteSpace))
            {
                error = "Each CORS rule must specify at least one non-empty AllowedOrigin.";
                return null;
            }
            if (rule.AllowedMethods is null || rule.AllowedMethods.Length == 0 || rule.AllowedMethods.Any(m => !ValidMethods.Contains(m)))
            {
                error = "Each CORS rule must specify valid AllowedMethods (GET, HEAD, PUT, POST, DELETE).";
                return null;
            }
            if (rule.MaxAgeSeconds is < 0 or > 86_400)
            {
                error = "MaxAgeSeconds must be between 0 and 86400.";
                return null;
            }
        }

        return JsonSerializer.Serialize(rules, JsonOptions);
    }

    public static BucketCorsRule? Match(
        IReadOnlyList<BucketCorsRule> rules,
        string? origin,
        string? method,
        string? requestedHeaders = null)
    {
        if (rules.Count == 0 || string.IsNullOrWhiteSpace(origin) || string.IsNullOrWhiteSpace(method))
            return null;

        var reqHeaders = string.IsNullOrWhiteSpace(requestedHeaders)
            ? Array.Empty<string>()
            : requestedHeaders.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (var rule in rules)
        {
            if (!rule.AllowedOrigins.Any(pattern => WildcardMatches(pattern, origin, ignoreCase: true)))
                continue;
            if (!rule.AllowedMethods.Any(m => string.Equals(m, method, StringComparison.OrdinalIgnoreCase)))
                continue;
            if (reqHeaders.Length > 0)
            {
                var allowed = rule.AllowedHeaders ?? Array.Empty<string>();
                if (!reqHeaders.All(h => allowed.Any(pattern => WildcardMatches(pattern, h, ignoreCase: true))))
                    continue;
            }
            return rule;
        }

        return null;
    }

    public static void ApplyHeaders(HttpResponse response, BucketCorsRule rule, string origin)
    {
        var allowAllOrigins = rule.AllowedOrigins.Contains("*", StringComparer.Ordinal);
        response.Headers.AccessControlAllowOrigin = allowAllOrigins ? "*" : origin;
        response.Headers.AccessControlAllowMethods = string.Join(", ", rule.AllowedMethods.Select(m => m.ToUpperInvariant()));
        if (rule.AllowedHeaders is { Length: > 0 })
            response.Headers.AccessControlAllowHeaders = string.Join(", ", rule.AllowedHeaders);
        if (rule.ExposeHeaders is { Length: > 0 })
            response.Headers.AccessControlExposeHeaders = string.Join(", ", rule.ExposeHeaders);
        if (rule.MaxAgeSeconds is > 0)
            response.Headers.AccessControlMaxAge = rule.MaxAgeSeconds.Value.ToString();
        response.Headers.Vary = "Origin, Access-Control-Request-Headers, Access-Control-Request-Method";
    }

    private static bool WildcardMatches(string pattern, string value, bool ignoreCase)
    {
        if (pattern == "*") return true;
        var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var starIndex = pattern.IndexOf('*');
        if (starIndex < 0) return string.Equals(pattern, value, comparison);

        var prefix = pattern[..starIndex];
        var suffix = pattern[(starIndex + 1)..];
        return value.Length >= prefix.Length + suffix.Length
            && value.StartsWith(prefix, comparison)
            && value.EndsWith(suffix, comparison);
    }
}
