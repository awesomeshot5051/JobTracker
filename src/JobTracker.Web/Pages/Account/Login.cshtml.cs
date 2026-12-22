using Microsoft.AspNetCore.RateLimiting;
using System.ComponentModel.DataAnnotations;
using JobTracker.Application.Security;
using JobTracker.Data.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JobTracker.Web.Pages.Account;

[EnableRateLimiting(JobTracker.Web.Infrastructure.WebHardeningExtensions.AuthPolicy)]
public partial class LoginModel(
    SignInManager<ApplicationUser> signInManager,
    UserManager<ApplicationUser> userManager,
    JobTracker.Web.Infrastructure.VaultSignIn vaultSignIn,
    ILogger<LoginModel> logger) : PageModel
{
    // One message for every failure (unknown email, wrong password, unconfirmed email, lockout)
    // so the page never reveals whether an account exists.
    private const string FailureMessage =
        "The email or password is wrong, the email is not confirmed yet, or the account is temporarily locked.";

    [BindProperty]
    public InputModel Input { get; set; } = new();

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    [TempData]
    public string? ErrorMessage { get; set; }

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
        {
            return Page();
        }

        var user = await userManager.FindByEmailAsync(Input.Email);
        if (user is not null)
        {
            var result = await signInManager.PasswordSignInAsync(user, Input.Password, Input.RememberMe, lockoutOnFailure: true);
            if (result.Succeeded || result.RequiresTwoFactor)
            {
                // The password is right, so it can open the vault now (it is not available at the second-factor step). The
                // key is held in server memory and is only used once the second factor is complete.
                await vaultSignIn.UnlockWithPasswordAsync(user.Id, Input.Password);
            }

            if (result.Succeeded)
            {
                LogSignedIn(logger, user.Id);
                return LocalRedirect(SafeReturnUrl());
            }

            if (result.RequiresTwoFactor)
            {
                return RedirectToPage("LoginWith2fa", new { ReturnUrl = SafeReturnUrl(), Input.RememberMe });
            }

            if (result.IsLockedOut)
            {
                LogLockedOut(logger, user.Id);
            }
        }

        ModelState.AddModelError(string.Empty, FailureMessage);
        return Page();
    }

    /// <summary>
    /// Passkey sign in. A passkey is user-verified (biometric or PIN) and bound to this site, so it counts as a
    /// second factor: the session is issued with the second-factor claim and the app opens right away.
    /// </summary>
    public async Task<IActionResult> OnPostPasskeyAsync(string? credentialJson)
    {
        const string failure = "That passkey did not work. Try again, or sign in another way.";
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
            // No passkey ceremony in progress (stale page or replay).
            ModelState.AddModelError(string.Empty, failure);
            return Page();
        }

        if (!assertion.Succeeded
            || !assertion.Passkey.IsUserVerified
            || !await signInManager.CanSignInAsync(assertion.User)
            || await userManager.IsLockedOutAsync(assertion.User)
            || !(await userManager.AddOrUpdatePasskeyAsync(assertion.User, assertion.Passkey)).Succeeded)
        {
            ModelState.AddModelError(string.Empty, failure);
            return Page();
        }

        await userManager.ResetAccessFailedCountAsync(assertion.User);
        await signInManager.SignInWithClaimsAsync(assertion.User, isPersistent: false, [SecondFactorService.SecondFactorClaim()]);
        LogPasskeySignedIn(logger, assertion.User.Id);
        return LocalRedirect(SafeReturnUrl());
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} signed in with a passkey")]
    private static partial void LogPasskeySignedIn(ILogger logger, string userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} signed in")]
    private static partial void LogSignedIn(ILogger logger, string userId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "User {UserId} is locked out")]
    private static partial void LogLockedOut(ILogger logger, string userId);

    private string SafeReturnUrl() => !string.IsNullOrEmpty(ReturnUrl) && Url.IsLocalUrl(ReturnUrl) ? ReturnUrl : "/";

    public sealed class InputModel
    {
        [Required, EmailAddress, StringLength(254)]
        public string Email { get; set; } = "";

        [Required, StringLength(128)]
        [DataType(DataType.Password)]
        public string Password { get; set; } = "";

        public bool RememberMe { get; set; }
    }
}
