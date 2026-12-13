using Microsoft.AspNetCore.Mvc.Filters;

namespace EazyStorage.Service.Areas.S3API;

public sealed partial class S3ProtocolController
{
    public override void OnActionExecuting(ActionExecutingContext context)
    {
        // Missing admin endpoints must not be interpreted as objects in an S3 bucket named "api".
        if (Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
        {
            context.Result = Problem(statusCode: StatusCodes.Status404NotFound,
                title: "Admin API endpoint not found",
                detail: "This service does not expose the requested admin API route. Deploy the matching EazyStorage.Service build and check reverse-proxy routing.");
            return;
        }
        base.OnActionExecuting(context);
    }
}
