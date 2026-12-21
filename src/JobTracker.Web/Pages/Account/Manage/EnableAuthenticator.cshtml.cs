using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using JobTracker.Application.Email;
using JobTracker.Application.Security;
using JobTracker.Data.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;

namespace JobTracker.Web.Pages.Account.Manage;

/// <summary>
/// Reachable with a password-only session (plain [Authorize]) so a new user can enroll. Every other page
/// requires the second factor, which this page grants once the authenticator code verifies.
/// </summary>
[EnableRateLimiting(Infrastructure.WebHardeningExtensions.AuthPolicy)]
public partial class EnableAuthenticatorModel(
    UserManager<ApplicationUser> userManager,
    SignInManager<ApplicationUser> signInManager,
    SecondFactorService secondFactor,
    AppEmailSender emailSender,
    IEmailThrottle emailThrottle,
    ILogger<EnableAuthenticatorModel> logger) : PageModel
{
    public string SharedKey { get; private set; } = "";

    public string QrCodeSvg { get; private set; } = "";

    public IReadOnlyList<string>? RecoveryCodes { get; private set; }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public async Task<IActionResult> OnGetAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return RedirectToPage("/Account/Login");
        }

        var redirect = await RedirectIfAlreadyEnrolledAsync(user);
        if (redirect is not null)
        {
            return redirect;
        }

        await LoadKeyAsync(user);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return RedirectToPage("/Account/Login");
        }

        var redirect = await RedirectIfAlreadyEnrolledAsync(user);
        if (redirect is not null)
        {
            return redirect;
        }

        if (!ModelState.IsValid)
        {
            await LoadKeyAsync(user);
            return Page();
        }

        var code = Input.Code.Replace(" ", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal);
        var valid = await userManager.VerifyTwoFactorTokenAsync(user, userManager.Options.Tokens.AuthenticatorTokenProvider, code);
        if (!valid)
        {
            ModelState.AddModelError("Input.Code", "That code is not valid. Check the code and the time on your phone, then try again.");
            await LoadKeyAsync(user);
            return Page();
        }

        await userManager.SetTwoFactorEnabledAsync(user, true);
        var codes = await userManager.GenerateNewTwoFactorRecoveryCodesAsync(user, 10);
        RecoveryCodes = codes?.ToList() ?? [];

        // The user just proved the second factor, so upgrade this session. Setting 2FA also changed the
        // security stamp, so this issues a fresh cookie that carries the new stamp.
        var current = await HttpContext.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        var properties = new AuthenticationProperties { IsPersistent = current.Properties?.IsPersistent ?? false };
        await signInManager.SignInWithClaimsAsync(user, properties,
            [new Claim(TwoFactorRequirement.AuthenticationMethodClaim, TwoFactorRequirement.MultiFactorValue)]);

        if (user.Email is { } address && emailThrottle.TryAcquire(address))
        {
            await emailSender.SendSecurityNoticeAsync(address, "an authenticator app was set up for two-factor sign in.");
        }

        LogEnrolled(logger, user.Id);
        return Page();
    }

    private async Task<IActionResult?> RedirectIfAlreadyEnrolledAsync(ApplicationUser user)
    {
        if (await secondFactor.MayEnrollAsync(User, user))
        {
            // Either no factor yet (first enrollment), or a verified session. A verified session with an
            // authenticator app already on is simply sent to the security page.
            return await userManager.GetTwoFactorEnabledAsync(user) ? RedirectToPage("Index") : null;
        }

        // A factor exists but this session has not proved it. An authenticator-app user must sign in properly;
        // a passkey user proves the passkey on the second-step page. Either way a password alone cannot add a factor.
        if (await userManager.GetTwoFactorEnabledAsync(user))
        {
            await signInManager.SignOutAsync();
            return RedirectToPage("/Account/Login");
        }

        return RedirectToPage("SecondFactor");
    }

    private async Task LoadKeyAsync(ApplicationUser user)
    {
        var key = await userManager.GetAuthenticatorKeyAsync(user);
        if (string.IsNullOrEmpty(key))
        {
            await userManager.ResetAuthenticatorKeyAsync(user);
            key = await userManager.GetAuthenticatorKeyAsync(user);
        }

        SharedKey = AuthenticatorSetup.FormatKey(key!);
        QrCodeSvg = AuthenticatorSetup.ToSvg(AuthenticatorSetup.BuildUri(user.Email ?? user.UserName ?? "user", key!));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} enrolled an authenticator app")]
    private static partial void LogEnrolled(ILogger logger, string userId);

    public sealed class InputModel
    {
        [Required, StringLength(9, MinimumLength = 6)]
        [DataType(DataType.Text)]
        public string Code { get; set; } = "";
    }
}
