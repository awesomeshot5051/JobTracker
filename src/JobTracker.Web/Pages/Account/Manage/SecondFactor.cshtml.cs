using JobTracker.Application.Security;
using JobTracker.Data.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;

namespace JobTracker.Web.Pages.Account.Manage;

/// <summary>
/// Where a password-only session lands. A user with no factor yet picks one to enroll. A user with a passkey
/// proves it here. (A user with an authenticator app never gets a password-only session: they sign in through
/// the code page instead.)
/// </summary>
[EnableRateLimiting(Infrastructure.WebHardeningExtensions.AuthPolicy)]
public partial class SecondFactorModel(
    UserManager<ApplicationUser> userManager,
    SignInManager<ApplicationUser> signInManager,
    ILogger<SecondFactorModel> logger) : PageModel
{
    public bool HasPasskeys { get; private set; }

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return RedirectToPage("/Account/Login");
        }

        if (SecondFactorService.SessionHasSecondFactor(User))
        {
            return LocalRedirect(SafeReturnUrl());
        }

        if (await userManager.GetTwoFactorEnabledAsync(user))
        {
            // Should not happen: an authenticator-app user cannot hold a password-only session. Start over.
            await signInManager.SignOutAsync();
            return RedirectToPage("/Account/Login");
        }

        HasPasskeys = (await userManager.GetPasskeysAsync(user)).Count > 0;
        return Page();
    }

    public async Task<IActionResult> OnPostPasskeyAsync(string? credentialJson)
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return RedirectToPage("/Account/Login");
        }

        HasPasskeys = (await userManager.GetPasskeysAsync(user)).Count > 0;
        const string failure = "That passkey did not work. Try again.";
        if (string.IsNullOrWhiteSpace(credentialJson))
        {
            ModelState.AddModelError(string.Empty, failure);
            return Page();
        }

        PasskeyAssertionResult<ApplicationUser> assertion;
        try
        {
            assertion = await signInManager.PerformPasskeyAssertionAsync(credentialJson);
        }
        catch (InvalidOperationException)
        {
            ModelState.AddModelError(string.Empty, failure);
            return Page();
        }

        // The passkey must belong to the user who just entered the password, not just to somebody.
        if (!assertion.Succeeded
            || !assertion.Passkey.IsUserVerified
            || !string.Equals(assertion.User.Id, user.Id, StringComparison.Ordinal)
            || !(await userManager.AddOrUpdatePasskeyAsync(user, assertion.Passkey)).Succeeded)
        {
            ModelState.AddModelError(string.Empty, failure);
            return Page();
        }

        var current = await HttpContext.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        var properties = new AuthenticationProperties { IsPersistent = current.Properties?.IsPersistent ?? false };
        await signInManager.SignInWithClaimsAsync(user, properties, [SecondFactorService.SecondFactorClaim()]);
        LogVerified(logger, user.Id);
        return LocalRedirect(SafeReturnUrl());
    }

    private string SafeReturnUrl() => !string.IsNullOrEmpty(ReturnUrl) && Url.IsLocalUrl(ReturnUrl) ? ReturnUrl : "/";

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} completed the second step with a passkey")]
    private static partial void LogVerified(ILogger logger, string userId);
}
