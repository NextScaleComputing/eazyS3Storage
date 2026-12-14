using EazyStorage.Service.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace EazyStorage.Service.Documentation;

public static class SwaggerConfiguration
{
    public static IServiceCollection AddManagementSwagger(this IServiceCollection services)
    {
        services.AddSwaggerGen(options =>
        {
            options.SwaggerDoc("v1", new OpenApiInfo
            {
                Title = "EazyStorage Management & Monitoring API",
                Version = "v1",
                Description = "Administrator APIs for whole-system monitoring (overview, health, disk, storage, cleanup), audit logs, "
                    + "buckets (CRUD, GB quotas, lifecycle, CORS, objects, recycle bin), file protection/WORM locks, users, S3 API keys, and DR/scrub operations. "
                    + "Authenticate with an Admin user via HTTP Basic auth or with the configured APIKey via Bearer auth. "
                    + "Use HTTPS outside local development. S3 endpoints require AWS Signature V4 and are not included."
            });
            options.DocInclusionPredicate((_, api) => api.ActionDescriptor.RouteValues.TryGetValue("area", out var area)
                && area == "AdminAPI" && api.ActionDescriptor.EndpointMetadata
                    .OfType<AuthorizeAttribute>().Any(x => x.Policy == AdminApiAuthentication.Policy));
            options.AddSecurityDefinition(AdminApiAuthentication.Scheme, new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                Description = "The configured AdminKey. S3 credentials do not apply."
            });
            options.AddSecurityRequirement(new OpenApiSecurityRequirement
            {
                [new OpenApiSecurityScheme { Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = AdminApiAuthentication.Scheme } }] = Array.Empty<string>()
            });
            options.OperationFilter<ManagementOperationFilter>();
        });
        return services;
    }

    public static IApplicationBuilder UseManagementSwagger(this IApplicationBuilder app)
    {
        app.UseSwagger();
        app.UseSwaggerUI(options =>
        {
            options.SwaggerEndpoint("v1/swagger.json", "EazyStorage Management & Monitoring API v1");
            options.DocumentTitle = "EazyStorage API documentation";
            options.EnableDeepLinking();
            options.DisplayRequestDuration();
            options.ConfigObject.PersistAuthorization = false;
        });
        return app;
    }
}

public sealed class ManagementOperationFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        var controller = context.ApiDescription.ActionDescriptor.RouteValues["controller"] ?? "Management";
        var action = context.ApiDescription.ActionDescriptor.RouteValues["action"] ?? context.MethodInfo.Name;
        operation.OperationId = controller + "_" + action;
        operation.Summary = (controller, action) switch
        {
            ("Monitoring", "GetOverview") => "Get whole-system monitoring overview",
            ("Monitoring", "GetHealth") => "Check system health (self, database, storage volume)",
            ("Monitoring", "GetDisk") => "Inspect storage volume disk capacity and thresholds",
            ("Monitoring", "GetStorage") => "Get per-bucket storage usage, object counts, and quota utilization",
            ("Monitoring", "GetCleanup") => "View cleanup policy, recent runs, and unresolved failures",
            ("Monitoring", "TriggerCleanup") => "Trigger an on-demand storage cleanup and usage reconciliation run",
            ("Audit", "List") => "Query paginated audit logs with filters",
            ("Buckets", "UpdateQuota") => "Set or remove a bucket quota in GB",
            ("Buckets", "GetLifecycle") => "Read per-bucket lifecycle overrides",
            ("Buckets", "UpdateLifecycle") => "Set per-bucket object expiration and retention overrides",
            ("Buckets", "GetCors") => "Read per-bucket CORS rules",
            ("Buckets", "UpdateCors") => "Configure per-bucket CORS rules",
            ("Buckets", "ListObjects") => "List active objects in a bucket",
            ("Buckets", "ListRecycledObjects") => "List recycled objects in a bucket",
            ("Buckets", "RestoreRecycledObject") => "Restore a recycled object back to active state",
            ("Buckets", "PurgeRecycledObject") => "Permanently purge one recycled object by key",
            ("Buckets", "RecycleBinCapabilities") => "Probe recycle-bin endpoint capabilities",
            ("ObjectProtection", "Get") => "Read file protection and WORM lock status",
            ("ObjectProtection", "Update") => "Enable or remove file protection",
            ("ObjectProtection", "UpdateLock") => "Set timed WORM Governance or Compliance lock",
            ("Operations", "GetDrReadiness") => "Check single-node disaster recovery readiness",
            ("Operations", "ExportDrManifest") => "Export metadata and configuration DR manifest",
            ("Operations", "GetScrubStatus") => "View integrity scrubber history and unresolved issues",
            ("Operations", "TriggerScrub") => "Run an on-demand blob integrity scrub",
            ("Users", "ResetPassword") => "Reset a user's password",
            ("Users", "Unlock") => "Unlock a locked-out user account",
            ("ApiKeys", "Suspend") => "Suspend an API key",
            ("ApiKeys", "Resume") => "Resume a suspended API key",
            ("ApiKeys", "Rotate") => "Rotate an API key secret with optional grace window",
            ("ApiKeys", "ClearPreviousSecret") => "End an API key rotation grace window immediately",
            ("ApiKeys", "Revoke") => "Permanently revoke an API key",
            _ => action + " " + controller
        };
        operation.Description = (controller, action) switch
        {
            ("Monitoring", "GetOverview") => "Returns a complete snapshot of system info, health checks, disk capacity, storage totals, users, API keys, cleanup status, and integrity scrub status.",
            ("Monitoring", "TriggerCleanup") => "Runs lifecycle expiration, abandoned multipart cleanup, recycle-bin purge, version retention pruning, and bucket usage reconciliation immediately.",
            ("Audit", "List") => "Returns paginated audit log entries filtered by action, actor, correlationId, bucketId, and UTC time range, along with distinct action names.",
            ("Buckets", "Create") => "Creates a bucket. Omit quotaGB or set it to null for unlimited storage (default). 1 GB = 1,000,000,000 bytes.",
            ("Buckets", "UpdateQuota") => "Set quotaGB to a nonnegative value, including fractions, or null for unlimited. All versions and recycled files count. Lowering the limit never deletes existing data.",
            ("Buckets", "Delete") => "Refused while active or recycled files remain. This operation cannot bypass retention.",
            ("Buckets", "ListObjects") => "Returns a paginated list of active objects in the bucket, optionally filtered by prefix or substring search.",
            ("Buckets", "ListRecycledObjects") => "Returns a paginated list of soft-deleted objects currently in the bucket's recycle bin.",
            ("Buckets", "RestoreRecycledObject") => "Restores a soft-deleted object from the bucket's recycle bin back to active storage.",
            ("ObjectProtection", "Update") => "Requires isProtected and a reason of up to 512 characters. Protection blocks deletion and version pruning. Restore recycled files first; pending historical removals cause a conflict.",
            ("ApiKeys", "Create") => "Creates an S3 API key scoped to all buckets or explicit bucket grants. Returns the secret key once.",
            ("ApiKeys", "Rotate") => "Generates a new S3 secret key (returned once). Optionally keeps the previous secret valid for graceHours (0-720) for zero-downtime rollover.",
            ("ApiKeys", "Delete") => "Permanently deletes a revoked API key. Active or suspended keys must be revoked first.",
            _ => "Requires administrator authentication via HTTP Basic (Admin user) or Bearer (configured APIKey)."
        };
        operation.Responses.TryAdd("401", new OpenApiResponse
        {
            Description = "Missing or invalid AdminKey."
        });
        operation.Responses.TryAdd("403", new OpenApiResponse { Description = "Administrator authorization required." });
        if (context.ApiDescription.RelativePath?.Contains('{') == true)
            operation.Responses.TryAdd("404", new OpenApiResponse { Description = "The requested resource does not exist." });
        if (context.ApiDescription.HttpMethod is "POST" or "PUT")
            operation.Responses.TryAdd("400", new OpenApiResponse { Description = "Invalid request or failed validation." });
        if ((controller, action) is ("Buckets", "Create" or "Update" or "Delete")
            or ("ObjectProtection", "Update" or "UpdateLock")
            or ("Users", "Create" or "Update" or "Delete")
            or ("ApiKeys", "Update" or "Suspend" or "Resume" or "Rotate" or "Delete"))
            operation.Responses.TryAdd("409", new OpenApiResponse { Description = "Resource state conflicts with the requested operation." });
    }
}
