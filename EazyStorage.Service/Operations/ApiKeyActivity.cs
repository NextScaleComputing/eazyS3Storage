using System.Linq.Expressions;
using EazyStorage.Infrastructure.Entities;

namespace EazyStorage.Service.Operations;

public static class ApiKeyActivity
{
    public const string RequestAction = "ApiKeyRequest";
    public const int RetentionDays = 7;
    private static readonly object ContextKey = new();

    public static Expression<Func<AuditLog, bool>> IsActivity =>
        entry => entry.Action == RequestAction || entry.Action == "ApiObjectUpload";

    public static void MarkVerified(HttpContext context, string accessKey, Guid? bucketId)
    {
        context.Items[ContextKey] = new VerifiedApiKey(accessKey, bucketId);
    }

    public static VerifiedApiKey? GetVerified(HttpContext context) =>
        context.Items.TryGetValue(ContextKey, out var value) ? value as VerifiedApiKey : null;

    public sealed record VerifiedApiKey(string AccessKey, Guid? BucketId);
}
