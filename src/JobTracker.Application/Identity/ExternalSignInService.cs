using System.Security.Claims;
using JobTracker.Application.Options;
using JobTracker.Data.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace JobTracker.Application.Identity;

public enum ExternalLoginOutcome
{
    /// <summary>Signed in (the session still needs a second factor like any other sign in).</summary>
    SignedIn,

    /// <summary>The user has an authenticator app: continue at the two-factor page.</summary>
    RequiresTwoFactor,

    LockedOut,

    /// <summary>A linked account exists but its email is not confirmed yet.</summary>
    EmailNotConfirmed,

    /// <summary>The provider gave no email address, so no account can be created or matched.</summary>
    EmailNotProvided,

    /// <summary>A new account was created but the email is unverified: send a confirmation link.</summary>
    ConfirmationEmailNeeded,

    /// <summary>A local account has this email and the two cannot be safely joined: send the owner a notice.</summary>
    ExistingAccountNotLinked,

    RegistrationClosed,

    Failed,
}

public sealed record ExternalLoginResult(ExternalLoginOutcome Outcome, ApplicationUser? User = null, string? Email = null);

/// <summary>
/// Decides what an external sign in means: sign in, link, or create. Accounts are never joined on a bare email
/// match. Joining needs a provider-verified email, and the existing account must have confirmed that same email.
/// </summary>
public sealed class ExternalSignInService(
    SignInManager<ApplicationUser> signInManager,
    UserManager<ApplicationUser> userManager,
    ExternalLoginOptions options,
    IOptions<RegistrationOptions> registration)
{
    public async Task<ExternalLoginResult> SignInAsync(ExternalLoginInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);

        var signIn = await signInManager.ExternalLoginSignInAsync(info.LoginProvider, info.ProviderKey, isPersistent: false, bypassTwoFactor: false);
        if (signIn.Succeeded)
        {
            return new(ExternalLoginOutcome.SignedIn, await userManager.FindByLoginAsync(info.LoginProvider, info.ProviderKey));
        }

        if (signIn.RequiresTwoFactor)
        {
            return new(ExternalLoginOutcome.RequiresTwoFactor);
        }

        if (signIn.IsLockedOut)
        {
            return new(ExternalLoginOutcome.LockedOut);
        }

        var linked = await userManager.FindByLoginAsync(info.LoginProvider, info.ProviderKey);
        if (linked is not null)
        {
            // Already linked but the sign in was refused (email not confirmed).
            return new(ExternalLoginOutcome.EmailNotConfirmed, linked, linked.Email);
        }

        var email = info.Principal.FindFirstValue(ClaimTypes.Email);
        if (string.IsNullOrWhiteSpace(email))
        {
            return new(ExternalLoginOutcome.EmailNotProvided);
        }

        var verified = ProviderVerifiedEmail(info);
        var existing = await userManager.FindByEmailAsync(email);
        return existing is null
            ? await CreateAsync(info, email, verified)
            : await JoinOrRefuseAsync(info, existing, email, verified);
    }

    private bool ProviderVerifiedEmail(ExternalLoginInfo info) =>
        options.SchemesWithVerifiedEmailClaim.Contains(info.LoginProvider)
        && bool.TryParse(info.Principal.FindFirstValue("email_verified"), out var verified)
        && verified;

    private async Task<ExternalLoginResult> CreateAsync(ExternalLoginInfo info, string email, bool verified)
    {
        if (!registration.Value.Enabled)
        {
            return new(ExternalLoginOutcome.RegistrationClosed);
        }

        var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = verified, CreatedAt = DateTimeOffset.UtcNow };
        if (!(await userManager.CreateAsync(user)).Succeeded)
        {
            return new(ExternalLoginOutcome.Failed);
        }

        if (!(await userManager.AddLoginAsync(user, info)).Succeeded)
        {
            // Do not leave an account with no way in that would block a retry.
            await userManager.DeleteAsync(user);
            return new(ExternalLoginOutcome.Failed);
        }

        // An unverified email must be confirmed by a link before the account can be used.
        return verified
            ? await FinishAsync(info)
            : new(ExternalLoginOutcome.ConfirmationEmailNeeded, user, email);
    }

    private async Task<ExternalLoginResult> JoinOrRefuseAsync(ExternalLoginInfo info, ApplicationUser existing, string email, bool verified)
    {
        if (!verified)
        {
            return new(ExternalLoginOutcome.ExistingAccountNotLinked, existing, email);
        }

        if (!existing.EmailConfirmed)
        {
            // Someone registered this address earlier but never proved they own it, and now the real owner has
            // proved it through the provider. Take the account away from whoever set that password.
            var token = await userManager.GenerateEmailConfirmationTokenAsync(existing);
            if (!(await userManager.ConfirmEmailAsync(existing, token)).Succeeded)
            {
                return new(ExternalLoginOutcome.Failed);
            }

            await StripCredentialsAsync(existing);
        }

        return !(await userManager.AddLoginAsync(existing, info)).Succeeded
            ? new(ExternalLoginOutcome.Failed)
            : await FinishAsync(info);
    }

    /// <summary>
    /// Removes everything the squatter could have set up on an account that was never confirmed: the password,
    /// any linked provider login (they may have used a provider that does not verify email), passkeys, and 2FA.
    /// </summary>
    private async Task StripCredentialsAsync(ApplicationUser user)
    {
        if (await userManager.HasPasswordAsync(user))
        {
            await userManager.RemovePasswordAsync(user);
        }

        foreach (var login in await userManager.GetLoginsAsync(user))
        {
            await userManager.RemoveLoginAsync(user, login.LoginProvider, login.ProviderKey);
        }

        foreach (var passkey in await userManager.GetPasskeysAsync(user))
        {
            await userManager.RemovePasskeyAsync(user, passkey.CredentialId);
        }

        await userManager.SetTwoFactorEnabledAsync(user, false);
        await userManager.UpdateSecurityStampAsync(user);
    }

    private async Task<ExternalLoginResult> FinishAsync(ExternalLoginInfo info)
    {
        var result = await signInManager.ExternalLoginSignInAsync(info.LoginProvider, info.ProviderKey, isPersistent: false, bypassTwoFactor: false);
        if (result.Succeeded)
        {
            return new(ExternalLoginOutcome.SignedIn, await userManager.FindByLoginAsync(info.LoginProvider, info.ProviderKey));
        }

        return result.RequiresTwoFactor ? new(ExternalLoginOutcome.RequiresTwoFactor) : new(ExternalLoginOutcome.Failed);
    }
}
