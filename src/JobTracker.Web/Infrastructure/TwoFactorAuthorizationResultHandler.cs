using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using JobTracker.Application.Security;

namespace JobTracker.Web.Infrastructure;

/// <summary>
/// A signed-in user whose session has no second factor (they have not enrolled yet) is sent to enrollment
/// instead of getting a bare 403 (the page lets them enroll or prove a factor). Everything else uses the default behavior (login redirect, 403).
/// </summary>
public sealed class TwoFactorAuthorizationResultHandler : IAuthorizationMiddlewareResultHandler
{
    public const string EnrollmentPath = "/Account/Manage/SecondFactor";

    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(authorizeResult);

        var missingSecondFactor = authorizeResult.Forbidden
            && authorizeResult.AuthorizationFailure?.FailedRequirements.OfType<TwoFactorRequirement>().Any() == true;
        if (missingSecondFactor)
        {
            context.Response.Redirect(EnrollmentPath);
            return Task.CompletedTask;
        }

        return _default.HandleAsync(next, context, policy, authorizeResult);
    }
}
