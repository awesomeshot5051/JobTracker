using System.Security.Claims;
using JobTracker.Data.Identity;
using Microsoft.AspNetCore.Identity;

namespace JobTracker.Application.Security;

/// <summary>
/// Answers "may this session add or change a second factor?". A password-only session may enroll the first
/// factor, but once a user has any factor (authenticator app or passkey) a password-only session must prove one
/// of them instead. Otherwise someone who stole only the password could enroll their own authenticator and walk in.
/// </summary>
public sealed class SecondFactorService(UserManager<ApplicationUser> userManager)
{
    public static bool SessionHasSecondFactor(ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        return principal.HasClaim(TwoFactorRequirement.AuthenticationMethodClaim, TwoFactorRequirement.MultiFactorValue);
    }

    public static Claim SecondFactorClaim() =>
        new(TwoFactorRequirement.AuthenticationMethodClaim, TwoFactorRequirement.MultiFactorValue);

    public async Task<bool> HasEnrolledFactorAsync(ApplicationUser user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return await userManager.GetTwoFactorEnabledAsync(user) || (await userManager.GetPasskeysAsync(user)).Count > 0;
    }

    /// <summary>True when the session already did a second factor, or the user has none enrolled yet.</summary>
    public async Task<bool> MayEnrollAsync(ClaimsPrincipal principal, ApplicationUser user) =>
        SessionHasSecondFactor(principal) || !await HasEnrolledFactorAsync(user);
}
