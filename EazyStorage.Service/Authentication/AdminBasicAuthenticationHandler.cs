using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using EazyStorage.Infrastructure.Entities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace EazyStorage.Service.Authentication;

public sealed class AdminBasicAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IAdminCredentialValidator credentialValidator,
    IConfiguration configuration)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var headers = Request.Headers.Authorization;
        if (headers.Count == 0)
            return AuthenticateResult.NoResult();
        if (headers.Count != 1 || headers[0] is not { Length: > 0 and <= 4096 } header
            || !AuthenticationHeaderValue.TryParse(header, out var authorization)
            || string.IsNullOrWhiteSpace(authorization.Parameter))
            return AuthenticateResult.Fail(AdminCredentialValidator.Message("InvalidKey"));

        try
        {
            if (string.Equals(authorization.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase))
            {
                var token = authorization.Parameter;
                if (!await credentialValidator.ValidateAsync(token, Context.RequestAborted))
                    return AuthenticateResult.Fail(AdminCredentialValidator.Message("InvalidKey"));

                var adminUsername = AdminCredentialValidator.GetAdminUsername(configuration);
                return Success(adminUsername, adminUsername, RoleNames.Admin);
            }

            if (string.Equals(authorization.Scheme, "Basic", StringComparison.OrdinalIgnoreCase))
            {
                var credentials = new UTF8Encoding(false, true).GetString(Convert.FromBase64String(authorization.Parameter));
                var separator = credentials.IndexOf(':');
                if (separator <= 0)
                    return AuthenticateResult.Fail(AdminCredentialValidator.Message("InvalidKey"));

                var username = credentials[..separator];
                var password = credentials[(separator + 1)..];
                if (string.IsNullOrEmpty(password))
                    return AuthenticateResult.Fail(AdminCredentialValidator.Message("InvalidKey"));

                var userService = Context.RequestServices.GetService<IUserService>();
                if (userService is not null)
                {
                    var result = await userService.AuthenticateAsync(username, password, Context.RequestAborted);
                    if (!result.Succeeded || result.User is null || result.User.Role != UserRole.Admin)
                        return AuthenticateResult.Fail(AdminCredentialValidator.Message("InvalidKey"));

                    return Success(result.User.Id.ToString(), result.User.Username, RoleNames.ToRoleName(result.User.Role));
                }

                var expectedAdmin = AdminCredentialValidator.GetAdminUsername(configuration);
                if (!string.Equals(username, expectedAdmin, StringComparison.Ordinal)
                    || !await credentialValidator.ValidateAsync(password, Context.RequestAborted))
                    return AuthenticateResult.Fail(AdminCredentialValidator.Message("InvalidKey"));

                return Success(expectedAdmin, expectedAdmin, RoleNames.Admin);
            }

            return AuthenticateResult.Fail(AdminCredentialValidator.Message("InvalidKey"));
        }
        catch (Exception exception) when (exception is FormatException or DecoderFallbackException)
        {
            return AuthenticateResult.Fail(AdminCredentialValidator.Message("InvalidKey"));
        }
    }

    private AuthenticateResult Success(string id, string name, string role)
    {
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, id),
            new Claim(ClaimTypes.Name, name),
            new Claim(ClaimTypes.Role, role)
        };
        var identity = new ClaimsIdentity(claims, Scheme.Name);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.Headers.WWWAuthenticate = "Bearer realm=\"EazyStorage Admin API\", Basic realm=\"EazyStorage Admin API\", charset=\"UTF-8\"";
        Response.Headers.CacheControl = "no-store";
        return base.HandleChallengeAsync(properties);
    }
}
