using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;

namespace EazyStorage.Service.Cluster;

public static class ClusterHmacAuthenticator
{
    public const string NodeHeader = "X-EazyCluster-Node";
    public const string TimestampHeader = "X-EazyCluster-Timestamp";
    public const string SignatureHeader = "X-EazyCluster-Signature";
    private const long MaxClockSkewSeconds = 300;

    public static void SignRequest(
        HttpRequestMessage request,
        string senderNodeId,
        string sharedSecret,
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(senderNodeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sharedSecret);

        var timestamp = (now ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var pathAndQuery = request.RequestUri?.PathAndQuery ?? "/";
        var signature = ComputeSignature(sharedSecret, request.Method.Method, pathAndQuery, timestamp, senderNodeId);

        request.Headers.Remove(NodeHeader);
        request.Headers.Remove(TimestampHeader);
        request.Headers.Remove(SignatureHeader);
        request.Headers.Add(NodeHeader, senderNodeId);
        request.Headers.Add(TimestampHeader, timestamp);
        request.Headers.Add(SignatureHeader, signature);
    }

    public static bool VerifyRequest(
        HttpRequest request,
        string? sharedSecret,
        out string? senderNodeId,
        out string error,
        DateTimeOffset? now = null)
    {
        senderNodeId = null;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(sharedSecret))
        {
            error = "Cluster shared secret is not configured.";
            return false;
        }

        var nodeHeader = request.Headers[NodeHeader].FirstOrDefault();
        var tsHeader = request.Headers[TimestampHeader].FirstOrDefault();
        var sigHeader = request.Headers[SignatureHeader].FirstOrDefault();

        if (string.IsNullOrWhiteSpace(nodeHeader) || string.IsNullOrWhiteSpace(tsHeader) || string.IsNullOrWhiteSpace(sigHeader))
        {
            error = "Missing cluster authentication headers.";
            return false;
        }

        if (!long.TryParse(tsHeader, NumberStyles.Integer, CultureInfo.InvariantCulture, out var unixSeconds))
        {
            error = "Invalid cluster timestamp header.";
            return false;
        }

        var currentSeconds = (now ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
        if (Math.Abs(currentSeconds - unixSeconds) > MaxClockSkewSeconds)
        {
            error = "Cluster request timestamp is outside the allowed skew window.";
            return false;
        }

        var pathAndQuery = request.Path.ToUriComponent() + request.QueryString.ToUriComponent();
        var expected = ComputeSignature(sharedSecret, request.Method, pathAndQuery, tsHeader, nodeHeader);
        if (!FixedTimeEqualsHex(expected, sigHeader))
        {
            error = "Invalid cluster HMAC signature.";
            return false;
        }

        senderNodeId = nodeHeader;
        return true;
    }

    public static string ComputeSignature(
        string sharedSecret,
        string httpMethod,
        string pathAndQuery,
        string timestamp,
        string senderNodeId)
    {
        var canonical = $"{httpMethod.ToUpperInvariant()}\n{pathAndQuery}\n{timestamp}\n{senderNodeId}";
        var keyBytes = Encoding.UTF8.GetBytes(sharedSecret);
        var dataBytes = Encoding.UTF8.GetBytes(canonical);
        var hash = HMACSHA256.HashData(keyBytes, dataBytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static bool FixedTimeEqualsHex(string expected, string provided)
    {
        var a = Encoding.UTF8.GetBytes(expected);
        var b = Encoding.UTF8.GetBytes(provided.Trim().ToLowerInvariant());
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class ClusterPeerAuthorizeAttribute : Attribute, IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var options = context.HttpContext.RequestServices.GetRequiredService<IOptions<ClusterOptions>>().Value;
        if (!options.Enabled)
        {
            context.Result = new NotFoundResult();
            return;
        }

        if (options.InternalPort is int internalPort
            && context.HttpContext.Connection.LocalPort > 0
            && context.HttpContext.Connection.LocalPort != internalPort)
        {
            context.Result = new StatusCodeResult(StatusCodes.Status403Forbidden);
            return;
        }

        if (!ClusterHmacAuthenticator.VerifyRequest(context.HttpContext.Request, options.SharedSecret, out _, out var error))
        {
            context.Result = new UnauthorizedObjectResult(new { error });
            return;
        }

        await next();
    }
}
