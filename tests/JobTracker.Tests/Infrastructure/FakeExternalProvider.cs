using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text.Encodings.Web;
using JobTracker.Application.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace JobTracker.Tests.Infrastructure;

/// <summary>What the pretend identity provider will say about the person who signs in.</summary>
public sealed class FakeProviderState
{
    public string Subject { get; set; } = Guid.NewGuid().ToString("N");

    public string? Email { get; set; }

    /// <summary>The raw email_verified claim value, or null to omit it.</summary>
    public string? EmailVerified { get; set; } = "true";

    public string Name { get; set; } = "Fake Person";
}

/// <summary>A stand-in for Google or LinkedIn so the external sign in rules can be tested without the internet.</summary>
public sealed class FakeExternalHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder), IAuthenticationRequestHandler
{
    public const string SchemeName = "Test";

    private static readonly ConcurrentDictionary<string, AuthenticationProperties> Pending = new();

    protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        var id = Guid.NewGuid().ToString("N");
        Pending[id] = properties;
        Response.Redirect("/signin-test?id=" + id);
        return Task.CompletedTask;
    }

    public async Task<bool> HandleRequestAsync()
    {
        if (!Request.Path.Equals("/signin-test", StringComparison.Ordinal))
        {
            return false;
        }

        if (!Pending.TryRemove(Request.Query["id"].ToString(), out var properties))
        {
            Response.StatusCode = 400;
            return true;
        }

        var state = Context.RequestServices.GetRequiredService<FakeProviderState>();
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, state.Subject), new(ClaimTypes.Name, state.Name) };
        if (state.Email is not null)
        {
            claims.Add(new Claim(ClaimTypes.Email, state.Email));
        }

        if (state.EmailVerified is not null)
        {
            claims.Add(new Claim("email_verified", state.EmailVerified));
        }

        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName));
        await Context.SignInAsync(IdentityConstants.ExternalScheme, principal, properties);
        Response.Redirect(properties.RedirectUri!);
        return true;
    }

    public static void Register(IServiceCollection services, FakeProviderState state)
    {
        services.AddSingleton(state);
        services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, FakeExternalHandler>(SchemeName, SchemeName, _ => { });
        services.RemoveAll<ExternalLoginOptions>();
        var external = new ExternalLoginOptions();
        external.SchemesWithVerifiedEmailClaim.Add(SchemeName);
        services.AddSingleton(external);
    }
}
