using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace EazyStorage.Service.Operations;

public sealed class AlertWebhookTarget
{
    public string Name { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string? Secret { get; set; }
    public string[] Events { get; set; } = [];
}

public sealed class AlertingOptions
{
    public const string SectionName = "Alerting";

    public List<AlertWebhookTarget> Webhooks { get; set; } = [];
    public int QuotaWarningPercent { get; set; } = 85;
}

public interface IAlertWebhookService
{
    Task SendAsync(string eventType, string severity, string summary, object? data = null, CancellationToken cancellationToken = default);
}

public sealed class AlertWebhookService(
    IOptions<AlertingOptions> options,
    IHttpClientFactory httpClientFactory,
    ILogger<AlertWebhookService> logger) : IAlertWebhookService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task SendAsync(
        string eventType,
        string severity,
        string summary,
        object? data = null,
        CancellationToken cancellationToken = default)
    {
        var targets = options.Value.Webhooks;
        if (targets is null || targets.Count == 0) return;

        var matching = targets.Where(t =>
            !string.IsNullOrWhiteSpace(t.Url)
            && Uri.TryCreate(t.Url, UriKind.Absolute, out var uri)
            && (uri.Scheme is "http" or "https")
            && (t.Events is null || t.Events.Length == 0
                || t.Events.Contains("*", StringComparer.Ordinal)
                || t.Events.Contains(eventType, StringComparer.OrdinalIgnoreCase)))
            .ToList();

        if (matching.Count == 0) return;

        var deliveryId = Guid.NewGuid().ToString("N");
        var payloadJson = JsonSerializer.Serialize(new
        {
            deliveryId,
            eventType,
            severity,
            summary,
            timestampUtc = DateTime.UtcNow,
            host = Environment.MachineName,
            data
        }, JsonOptions);

        var client = httpClientFactory.CreateClient("AlertWebhooks");
        foreach (var target in matching)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, target.Url)
                {
                    Content = new StringContent(payloadJson, Encoding.UTF8, "application/json")
                };
                request.Headers.TryAddWithoutValidation("X-EazyStorage-Event", eventType);
                request.Headers.TryAddWithoutValidation("X-EazyStorage-Delivery", deliveryId);
                if (!string.IsNullOrEmpty(target.Secret))
                {
                    var signature = ComputeHmacSha256(target.Secret, payloadJson);
                    request.Headers.TryAddWithoutValidation("X-EazyStorage-Signature", $"sha256={signature}");
                }

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
                using var response = await client.SendAsync(request, timeoutCts.Token);
                if (!response.IsSuccessStatusCode)
                {
                    logger.LogWarning(
                        "Alert webhook '{WebhookName}' returned HTTP {StatusCode} for event {EventType}.",
                        target.Name,
                        (int)response.StatusCode,
                        eventType);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Failed to deliver alert webhook '{WebhookName}' for event {EventType}.", target.Name, eventType);
            }
        }
    }

    public static string ComputeHmacSha256(string secret, string payload)
    {
        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
