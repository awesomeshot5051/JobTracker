using Microsoft.AspNetCore.Authorization;

namespace JobTracker.Application.Security;

/// <summary>
/// The signed-in session must have completed a second factor. Identity adds the claim amr=mfa when a user
/// signs in with an authenticator code or recovery code. Users with no second factor enrolled only get a
/// password session (no such claim), so this requirement keeps them out of every page until they enroll.
/// </summary>
public sealed class TwoFactorRequirement : IAuthorizationRequirement
{
    public const string AuthenticationMethodClaim = "amr";
    public const string MultiFactorValue = "mfa";
}

public sealed class TwoFactorHandler : AuthorizationHandler<TwoFactorRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, TwoFactorRequirement requirement)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.User.HasClaim(TwoFactorRequirement.AuthenticationMethodClaim, TwoFactorRequirement.MultiFactorValue))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
