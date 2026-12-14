using Microsoft.AspNetCore.Authentication;

namespace EazyStorage.Service.Authentication;

public static class AdminApiAuthentication
{
    public const string Scheme = "AdminBasic";
    public const string Policy = "AdminApi";

    public static IServiceCollection AddAdminApiAuthentication(this IServiceCollection services)
    {
        services.AddScoped<AdminCredentialValidator>();
        services.AddScoped<IAdminCredentialValidator>(provider => provider.GetRequiredService<AdminCredentialValidator>());
        services.AddAuthentication()
            .AddScheme<AuthenticationSchemeOptions, AdminBasicAuthenticationHandler>(Scheme, _ => { });
        services.AddAuthorization(options => options.AddPolicy(Policy, policy =>
        {
            policy.AddAuthenticationSchemes(Scheme);
            policy.RequireAuthenticatedUser();
            policy.RequireRole(RoleNames.Admin);
        }));
        return services;
    }
}
