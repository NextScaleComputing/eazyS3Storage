using System.Globalization;
using System.Resources;
using System.Security.Cryptography;
using System.Text;

namespace EazyStorage.Service.Authentication;

public interface IAdminCredentialValidator
{
    /// <summary>Validates the configured administrator key.</summary>
    Task<bool> ValidateAsync(string adminKey, CancellationToken cancellationToken);
}

public sealed class AdminCredentialValidator(IConfiguration configuration) : IAdminCredentialValidator
{
    private readonly string? configuredKey = GetConfiguredKey(configuration);
    private static readonly ResourceManager Messages = new("EazyStorage.Service.Authentication.AdminAuthenticationMessages", typeof(AdminCredentialValidator).Assembly);

    public const string DefaultAdminUsername = "admin";
    public const string DefaultApiKey = "P@ssw0rd@1";
    internal const string KeyVersionClaim = "eazystorage:admin-key-version";
    internal const string SecurityStampClaim = "eazystorage:security-stamp";

    internal static string Message(string name) => Messages.GetString(name, CultureInfo.CurrentUICulture) ?? name;

    public static string GetConfiguredKey(IConfiguration configuration)
    {
        var apiKey = configuration["APIKey"];
        if (!string.IsNullOrWhiteSpace(apiKey)) return apiKey;

        var configured = configuration["Admin:Password"] ?? configuration["AdminKey"];
        return string.IsNullOrWhiteSpace(configured) ? DefaultApiKey : configured;
    }

    public static string GetAdminUsername(IConfiguration configuration)
    {
        var configured = configuration["Admin:Username"]?.Trim();
        return string.IsNullOrWhiteSpace(configured) ? DefaultAdminUsername : configured;
    }

    public static string GetAdminPassword(IConfiguration configuration)
    {
        var adminPassword = configuration["Admin:Password"];
        if (!string.IsNullOrWhiteSpace(adminPassword)) return adminPassword;

        if (adminPassword is null)
        {
            var legacyAdminKey = configuration["AdminKey"];
            if (!string.IsNullOrWhiteSpace(legacyAdminKey)) return legacyAdminKey;
        }

        var apiKey = configuration["APIKey"];
        if (!string.IsNullOrWhiteSpace(apiKey)) return apiKey;

        return DefaultApiKey;
    }

    public static string GetDefaultS3AccessKey(IConfiguration configuration)
    {
        var configured = configuration["S3:DefaultAccessKey"]?.Trim();
        return string.IsNullOrWhiteSpace(configured) ? GetConfiguredKey(configuration).Trim() : configured;
    }

    public static string GetDefaultS3SecretKey(IConfiguration configuration)
    {
        var configured = configuration["S3:DefaultSecretKey"];
        return string.IsNullOrWhiteSpace(configured) ? GetConfiguredKey(configuration).Trim() : configured;
    }

    public static bool IsUsingDefaultAdminPassword(IConfiguration configuration) =>
        string.Equals(GetAdminPassword(configuration), DefaultApiKey, StringComparison.Ordinal);

    public static bool IsUsingDefaultS3Key(IConfiguration configuration) =>
        string.Equals(GetDefaultS3AccessKey(configuration), DefaultApiKey, StringComparison.Ordinal) ||
        string.Equals(GetDefaultS3SecretKey(configuration), DefaultApiKey, StringComparison.Ordinal);

    /// <summary>Compares key digests in constant time without accessing the database.</summary>
    public Task<bool> ValidateAsync(string adminKey, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(!string.IsNullOrWhiteSpace(configuredKey)
            && !string.IsNullOrWhiteSpace(adminKey)
            && adminKey.Length <= 2048
            && FixedTimeEquals(configuredKey, adminKey));
    }

    internal static bool FixedTimeEquals(string left, string right) =>
        CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(left)),
            SHA256.HashData(Encoding.UTF8.GetBytes(right)));

    internal string? GetKeyVersion() => string.IsNullOrWhiteSpace(configuredKey)
        ? null
        : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(configuredKey)));
}
