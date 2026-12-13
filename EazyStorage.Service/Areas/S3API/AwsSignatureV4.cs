using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace EazyStorage.Service.Areas.S3API;

internal enum SigV4FailureReason
{
    None,
    Malformed,
    TimeSkewed,
    Expired,
    PayloadHashMismatch,
    SignatureMismatch
}

internal sealed record SigV4VerificationResult(
    bool Succeeded,
    SigV4FailureReason FailureReason = SigV4FailureReason.None,
    string? DeferredExpectedSha256 = null);

internal static class AwsSignatureV4
{
    public const string Algorithm = "AWS4-HMAC-SHA256";
    public static readonly TimeSpan MaxClockSkew = TimeSpan.FromMinutes(15);
    public const int MaxPresignedExpirySeconds = 604_800; // 7 days

    public static bool TryGetAccessKey(HttpRequest request, out string accessKey, out bool isPresigned)
    {
        var authorization = request.Headers.Authorization.FirstOrDefault();
        const string prefix = Algorithm + " ";
        if (authorization is not null && authorization.StartsWith(prefix, StringComparison.Ordinal))
        {
            var credential = authorization[prefix.Length..].Split(',', StringSplitOptions.TrimEntries)
                .FirstOrDefault(x => x.StartsWith("Credential=", StringComparison.Ordinal));
            var parsed = credential?["Credential=".Length..].Split('/')[0];
            if (!string.IsNullOrWhiteSpace(parsed))
            {
                accessKey = parsed;
                isPresigned = false;
                return true;
            }
        }

        if (string.Equals(request.Query["X-Amz-Algorithm"].ToString(), Algorithm, StringComparison.Ordinal))
        {
            var credential = request.Query["X-Amz-Credential"].ToString();
            var parsed = credential.Split('/')[0];
            if (!string.IsNullOrWhiteSpace(parsed))
            {
                accessKey = parsed;
                isPresigned = true;
                return true;
            }
        }

        accessKey = string.Empty;
        isPresigned = false;
        return false;
    }

    public static async Task<bool> VerifyAsync(
        HttpRequest request,
        string accessKey,
        string secret,
        string region,
        string service,
        CancellationToken cancellationToken)
    {
        var result = await VerifyDetailedAsync(
            request,
            accessKey,
            secret,
            region,
            service,
            verifyBodyHashInline: true,
            utcNow: null,
            cancellationToken: cancellationToken);
        return result.Succeeded;
    }

    public static async Task<SigV4VerificationResult> VerifyDetailedAsync(
        HttpRequest request,
        string accessKey,
        string secret,
        string region,
        string service,
        bool verifyBodyHashInline = true,
        DateTimeOffset? utcNow = null,
        CancellationToken cancellationToken = default)
    {
        var now = utcNow ?? DateTimeOffset.UtcNow;
        if (string.Equals(request.Query["X-Amz-Algorithm"].ToString(), Algorithm, StringComparison.Ordinal))
            return VerifyPresigned(request, accessKey, secret, region, service, now);

        return await VerifyHeaderSignedAsync(request, accessKey, secret, region, service, verifyBodyHashInline, now, cancellationToken);
    }

    private static SigV4VerificationResult VerifyPresigned(
        HttpRequest request,
        string accessKey,
        string secret,
        string region,
        string service,
        DateTimeOffset now)
    {
        var credential = request.Query["X-Amz-Credential"].ToString();
        var dateText = request.Query["X-Amz-Date"].ToString();
        var expiresText = request.Query["X-Amz-Expires"].ToString();
        var signedHeaders = request.Query["X-Amz-SignedHeaders"].ToString();
        var signature = request.Query["X-Amz-Signature"].ToString();

        if (string.IsNullOrWhiteSpace(credential)
            || string.IsNullOrWhiteSpace(dateText)
            || string.IsNullOrWhiteSpace(expiresText)
            || string.IsNullOrWhiteSpace(signedHeaders)
            || string.IsNullOrWhiteSpace(signature))
            return new(false, SigV4FailureReason.Malformed);

        if (!DateTimeOffset.TryParseExact(dateText, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var timestamp))
            return new(false, SigV4FailureReason.Malformed);

        if (!int.TryParse(expiresText, NumberStyles.None, CultureInfo.InvariantCulture, out var expiresSeconds)
            || expiresSeconds is < 1 or > MaxPresignedExpirySeconds)
            return new(false, SigV4FailureReason.Malformed);

        if (timestamp > now + MaxClockSkew)
            return new(false, SigV4FailureReason.TimeSkewed);

        if (now > timestamp.AddSeconds(expiresSeconds))
            return new(false, SigV4FailureReason.Expired);

        var credentialParts = credential.Split('/');
        if (credentialParts.Length != 5 ||
            !string.Equals(credentialParts[0], accessKey, StringComparison.Ordinal) ||
            !string.Equals(credentialParts[1], timestamp.ToString("yyyyMMdd", CultureInfo.InvariantCulture), StringComparison.Ordinal) ||
            !string.Equals(credentialParts[2], region, StringComparison.Ordinal) ||
            !string.Equals(credentialParts[3], service, StringComparison.Ordinal) ||
            !string.Equals(credentialParts[4], "aws4_request", StringComparison.Ordinal))
            return new(false, SigV4FailureReason.SignatureMismatch);

        var signedHeaderNames = signedHeaders.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (!signedHeaderNames.Contains("host", StringComparer.Ordinal) ||
            signedHeaderNames.Any(x => !HasHeader(request, x) && !string.Equals(x, "host", StringComparison.Ordinal)))
            return new(false, SigV4FailureReason.Malformed);

        var canonicalHeaders = BuildCanonicalHeaders(request, signedHeaderNames);
        var canonicalSignedHeaders = string.Join(';', signedHeaderNames.OrderBy(x => x, StringComparer.Ordinal));
        var canonicalQuery = CanonicalQuery(request.Query, excludeSignature: true);
        var canonicalRequest = string.Join('\n',
            request.Method,
            CanonicalUri(request.Path),
            canonicalQuery,
            canonicalHeaders,
            canonicalSignedHeaders,
            "UNSIGNED-PAYLOAD");

        var scope = string.Join('/', credentialParts[1..]);
        var stringToSign = string.Join('\n',
            Algorithm,
            timestamp.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture),
            scope,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRequest))).ToLowerInvariant());
        var signingKey = DeriveSigningKey(secret, credentialParts[1], region, service);
        var expectedSignature = Convert.ToHexString(HMACSHA256.HashData(signingKey, Encoding.UTF8.GetBytes(stringToSign))).ToLowerInvariant();
        var valid = CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expectedSignature),
            Encoding.UTF8.GetBytes(signature.ToLowerInvariant()));

        return valid ? new(true) : new(false, SigV4FailureReason.SignatureMismatch);
    }

    private static async Task<SigV4VerificationResult> VerifyHeaderSignedAsync(
        HttpRequest request,
        string accessKey,
        string secret,
        string region,
        string service,
        bool verifyBodyHashInline,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!request.Headers.TryGetValue("Authorization", out var authorizationValues) ||
            !request.Headers.TryGetValue("X-Amz-Date", out var dateValues) ||
            !DateTimeOffset.TryParseExact(dateValues.ToString(), "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var timestamp))
            return new(false, SigV4FailureReason.Malformed);

        if (Math.Abs((now - timestamp).TotalMinutes) > MaxClockSkew.TotalMinutes)
            return new(false, SigV4FailureReason.TimeSkewed);

        var authorization = authorizationValues.ToString();
        const string prefix = Algorithm + " ";
        if (!authorization.StartsWith(prefix, StringComparison.Ordinal))
            return new(false, SigV4FailureReason.Malformed);

        var parts = authorization[prefix.Length..].Split(',', StringSplitOptions.TrimEntries);
        var credential = GetAuthorizationValue(parts, "Credential");
        var signedHeaders = GetAuthorizationValue(parts, "SignedHeaders");
        var signature = GetAuthorizationValue(parts, "Signature");
        if (credential is null || signedHeaders is null || signature is null)
            return new(false, SigV4FailureReason.Malformed);

        var credentialParts = credential.Split('/');
        if (credentialParts.Length != 5 ||
            !string.Equals(credentialParts[0], accessKey, StringComparison.Ordinal) ||
            !string.Equals(credentialParts[1], timestamp.ToString("yyyyMMdd", CultureInfo.InvariantCulture), StringComparison.Ordinal) ||
            !string.Equals(credentialParts[2], region, StringComparison.Ordinal) ||
            !string.Equals(credentialParts[3], service, StringComparison.Ordinal) ||
            !string.Equals(credentialParts[4], "aws4_request", StringComparison.Ordinal))
            return new(false, SigV4FailureReason.SignatureMismatch);

        var signedHeaderNames = signedHeaders.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (!signedHeaderNames.Contains("host", StringComparer.Ordinal) ||
            signedHeaderNames.Any(x => !HasHeader(request, x) && !string.Equals(x, "host", StringComparison.Ordinal)))
            return new(false, SigV4FailureReason.Malformed);

        var payloadHash = request.Headers["X-Amz-Content-Sha256"].ToString();
        if (string.IsNullOrWhiteSpace(payloadHash))
        {
            request.EnableBuffering();
            request.Body.Position = 0;
            payloadHash = Convert.ToHexString(await SHA256.HashDataAsync(request.Body, cancellationToken)).ToLowerInvariant();
            request.Body.Position = 0;
        }

        var isStreamingPayload = payloadHash.StartsWith("STREAMING-", StringComparison.Ordinal);
        string? deferredSha256 = null;

        if (!isStreamingPayload && !string.Equals(payloadHash, "UNSIGNED-PAYLOAD", StringComparison.Ordinal))
        {
            try
            {
                if (Convert.FromHexString(payloadHash).Length != 32)
                    return new(false, SigV4FailureReason.Malformed);
            }
            catch (FormatException)
            {
                return new(false, SigV4FailureReason.Malformed);
            }

            if (verifyBodyHashInline)
            {
                request.EnableBuffering();
                request.Body.Position = 0;
                var actualPayloadHash = Convert.ToHexString(await SHA256.HashDataAsync(request.Body, cancellationToken)).ToLowerInvariant();
                request.Body.Position = 0;
                if (!CryptographicOperations.FixedTimeEquals(
                        Encoding.UTF8.GetBytes(actualPayloadHash),
                        Encoding.UTF8.GetBytes(payloadHash.ToLowerInvariant())))
                    return new(false, SigV4FailureReason.PayloadHashMismatch);
            }
            else
            {
                deferredSha256 = payloadHash.ToLowerInvariant();
            }
        }

        var canonicalHeaders = BuildCanonicalHeaders(request, signedHeaderNames);
        var canonicalSignedHeaders = string.Join(';', signedHeaderNames.OrderBy(x => x, StringComparer.Ordinal));
        var canonicalRequest = string.Join('\n',
            request.Method,
            CanonicalUri(request.Path),
            CanonicalQuery(request.Query, excludeSignature: false),
            canonicalHeaders,
            canonicalSignedHeaders,
            payloadHash);

        var scope = string.Join('/', credentialParts[1..]);
        var stringToSign = string.Join('\n',
            Algorithm,
            timestamp.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture),
            scope,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRequest))).ToLowerInvariant());
        var signingKey = DeriveSigningKey(secret, credentialParts[1], region, service);
        var expectedSignature = Convert.ToHexString(HMACSHA256.HashData(signingKey, Encoding.UTF8.GetBytes(stringToSign))).ToLowerInvariant();
        var valid = CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expectedSignature),
            Encoding.UTF8.GetBytes(signature.ToLowerInvariant()));

        return valid
            ? new(true, SigV4FailureReason.None, deferredSha256)
            : new(false, SigV4FailureReason.SignatureMismatch);
    }

    private static string BuildCanonicalHeaders(HttpRequest request, string[] signedHeaderNames) =>
        string.Join("", signedHeaderNames.OrderBy(x => x, StringComparer.Ordinal).Select(name =>
        {
            var value = string.Equals(name, "host", StringComparison.Ordinal)
                ? request.Host.Value?.ToLowerInvariant() ?? string.Empty
                : GetHeader(request, name);
            return $"{name}:{NormalizeHeaderValue(value)}\n";
        }));

    private static string? GetAuthorizationValue(IEnumerable<string> parts, string name) =>
        parts.FirstOrDefault(x => x.StartsWith(name + "=", StringComparison.Ordinal))?[(name.Length + 1)..].Trim();

    private static string NormalizeHeaderValue(string value) =>
        string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static bool HasHeader(HttpRequest request, string name) =>
        request.Headers.ContainsKey(name) ||
        (string.Equals(name, "content-type", StringComparison.Ordinal) && request.ContentType is not null) ||
        (string.Equals(name, "content-length", StringComparison.Ordinal) && request.ContentLength.HasValue);

    private static string GetHeader(HttpRequest request, string name) =>
        request.Headers.TryGetValue(name, out var value)
            ? value.ToString()
            : string.Equals(name, "content-type", StringComparison.Ordinal)
                ? request.ContentType ?? string.Empty
            : string.Equals(name, "content-length", StringComparison.Ordinal)
                ? request.ContentLength?.ToString(CultureInfo.InvariantCulture) ?? string.Empty
                : string.Empty;

    private static string CanonicalUri(PathString path)
    {
        var value = path.HasValue ? path.Value! : "/";
        return string.Join('/', value.Split('/').Select(Uri.EscapeDataString));
    }

    private static string CanonicalQuery(IQueryCollection query, bool excludeSignature) =>
        string.Join('&', query
            .Where(x => !excludeSignature || !string.Equals(x.Key, "X-Amz-Signature", StringComparison.Ordinal))
            .SelectMany(x => x.Value.Select(value =>
                (Key: Uri.EscapeDataString(x.Key), Value: Uri.EscapeDataString(value ?? string.Empty))))
            .OrderBy(x => x.Key, StringComparer.Ordinal)
            .ThenBy(x => x.Value, StringComparer.Ordinal)
            .Select(x => $"{x.Key}={x.Value}"));

    public static byte[] DeriveSigningKey(string secret, string date, string region, string service)
    {
        var dateKey = HMACSHA256.HashData(Encoding.UTF8.GetBytes("AWS4" + secret), Encoding.UTF8.GetBytes(date));
        var regionKey = HMACSHA256.HashData(dateKey, Encoding.UTF8.GetBytes(region));
        var serviceKey = HMACSHA256.HashData(regionKey, Encoding.UTF8.GetBytes(service));
        return HMACSHA256.HashData(serviceKey, Encoding.UTF8.GetBytes("aws4_request"));
    }
}
