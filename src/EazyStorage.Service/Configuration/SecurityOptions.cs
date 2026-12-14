using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Http;

namespace EazyStorage.Service.Configuration;

public sealed class ProxyOptions
{
    public const string SectionName = "Proxy";

    public bool TrustForwardedHeaders { get; set; }

    public string[] KnownProxies { get; set; } = [];

    public CookieSecurePolicy CookieSecurePolicy { get; set; } = CookieSecurePolicy.SameAsRequest;
}

public sealed class RateLimitingOptions
{
    public const string SectionName = "RateLimiting";

    public bool Enabled { get; set; } = true;

    [Range(1, 100_000)]
    public int LoginPermitLimit { get; set; } = 20;

    [Range(1, 100_000)]
    public int AdminApiPermitLimit { get; set; } = 120;

    [Range(1, 1_000_000)]
    public int S3PermitLimit { get; set; } = 600;
}

public static class RateLimitPolicies
{
    public const string Login = "LoginRateLimit";
    public const string AdminApi = "AdminApiRateLimit";
    public const string S3 = "S3RateLimit";
}
