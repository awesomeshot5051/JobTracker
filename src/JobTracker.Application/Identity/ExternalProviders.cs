using JobTracker.Application.Options;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace JobTracker.Application.Identity;

/// <summary>
/// External sign-in providers. Each one is enabled only when both Authentication:{Provider}:ClientId and
/// Authentication:{Provider}:ClientSecret are configured, so a fresh clone runs with none of them.
/// Official ASP.NET Core handlers are used for all four (LinkedIn through its OpenID Connect discovery document).
/// </summary>
public static class ExternalProviders
{
    public const string Google = "Google";
    public const string Microsoft = "Microsoft";
    public const string Facebook = "Facebook";
    public const string LinkedIn = "LinkedIn";

    public static IServiceCollection AddJobTrackerExternalLogins(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddSingleton<ExternalLoginOptions>();

        var auth = services.AddAuthentication();

        if (TryGetCredentials(configuration, Google, out var googleId, out var googleSecret))
        {
            auth.AddGoogle(Google, o =>
            {
                o.ClientId = googleId;
                o.ClientSecret = googleSecret;
                o.SignInScheme = IdentityConstants.ExternalScheme;
                o.CorrelationCookie.SecurePolicy = CookieSecurePolicy.Always;
                o.ClaimActions.MapJsonKey("email_verified", "email_verified");
            });
        }

        if (TryGetCredentials(configuration, Microsoft, out var msId, out var msSecret))
        {
            auth.AddMicrosoftAccount(Microsoft, o =>
            {
                o.ClientId = msId;
                o.ClientSecret = msSecret;
                o.SignInScheme = IdentityConstants.ExternalScheme;
                o.CorrelationCookie.SecurePolicy = CookieSecurePolicy.Always;
            });
        }

        if (TryGetCredentials(configuration, Facebook, out var fbId, out var fbSecret))
        {
            auth.AddFacebook(Facebook, o =>
            {
                o.AppId = fbId;
                o.AppSecret = fbSecret;
                o.SignInScheme = IdentityConstants.ExternalScheme;
                o.CorrelationCookie.SecurePolicy = CookieSecurePolicy.Always;
            });
        }

        if (TryGetCredentials(configuration, LinkedIn, out var liId, out var liSecret))
        {
            // "Sign In with LinkedIn using OpenID Connect": standard OIDC with LinkedIn's discovery document.
            auth.AddOpenIdConnect(LinkedIn, LinkedIn, o =>
            {
                o.Authority = "https://www.linkedin.com/oauth";
                o.ClientId = liId;
                o.ClientSecret = liSecret;
                o.ResponseType = "code";
                o.UsePkce = false;
                o.CallbackPath = "/signin-linkedin";
                o.SignedOutCallbackPath = "/signout-callback-linkedin";
                o.SignInScheme = IdentityConstants.ExternalScheme;
                o.SaveTokens = false;
                o.MapInboundClaims = false;
                o.GetClaimsFromUserInfoEndpoint = false;
                o.Scope.Clear();
                o.Scope.Add("openid");
                o.Scope.Add("profile");
                o.Scope.Add("email");
                o.NonceCookie.SecurePolicy = CookieSecurePolicy.Always;
                o.CorrelationCookie.SecurePolicy = CookieSecurePolicy.Always;
                o.Events = new OpenIdConnectEvents { OnTokenValidated = MapLinkedInClaims };
            });
        }

        return services;
    }

    /// <summary>
    /// Identity reads ClaimTypes.NameIdentifier and ClaimTypes.Email. With inbound claim mapping off, LinkedIn's
    /// "sub", "email", and "name" claims keep their short names, so copy them to the types Identity looks for.
    /// </summary>
    private static Task MapLinkedInClaims(TokenValidatedContext context)
    {
        if (context.Principal?.Identity is System.Security.Claims.ClaimsIdentity identity)
        {
            CopyClaim(identity, "sub", System.Security.Claims.ClaimTypes.NameIdentifier);
            CopyClaim(identity, "email", System.Security.Claims.ClaimTypes.Email);
            CopyClaim(identity, "name", System.Security.Claims.ClaimTypes.Name);
        }

        return Task.CompletedTask;
    }

    private static void CopyClaim(System.Security.Claims.ClaimsIdentity identity, string from, string to)
    {
        var value = identity.FindFirst(from)?.Value;
        if (!string.IsNullOrEmpty(value) && identity.FindFirst(to) is null)
        {
            identity.AddClaim(new System.Security.Claims.Claim(to, value));
        }
    }

    private static bool TryGetCredentials(IConfiguration configuration, string provider, out string id, out string secret)
    {
        id = configuration[$"Authentication:{provider}:ClientId"] ?? "";
        secret = configuration[$"Authentication:{provider}:ClientSecret"] ?? "";
        return !string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(secret);
    }
}
