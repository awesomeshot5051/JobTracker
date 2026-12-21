using System.Text;
using JobTracker.Application.Email;
using JobTracker.Application.Identity;
using JobTracker.Data.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.WebUtilities;

namespace JobTracker.Web.Pages.Account;

public partial class ExternalLoginModel(
    SignInManager<ApplicationUser> signInManager,
    UserManager<ApplicationUser> userManager,
    ExternalSignInService externalSignIn,
    IEmailSender<ApplicationUser> emailSender,
    AppEmailSender appEmailSender,
    IEmailThrottle emailThrottle,
    ILogger<ExternalLoginModel> logger) : PageModel
{
    // Generic on purpose: never confirm to a visitor whether an account exists.
    private const string SignInFailed = "That sign in did not work. Try again, or use another sign-in method.";

    [TempData]
    public string? ErrorMessage { get; set; }

    /// <summary>Starts the provider sign in. A plain link works because the provider flow is protected by state and correlation cookies.</summary>
    public async Task<IActionResult> OnGetAsync(string? provider, string? returnUrl)
    {
        var schemes = await signInManager.GetExternalAuthenticationSchemesAsync();
        if (string.IsNullOrEmpty(provider) || !schemes.Any(s => string.Equals(s.Name, provider, StringComparison.Ordinal)))
        {
            ErrorMessage = "That sign-in provider is not available.";
            return RedirectToPage("Login");
        }

        var redirectUrl = Url.Page("./ExternalLogin", pageHandler: "Callback", values: new { returnUrl });
        var properties = signInManager.ConfigureExternalAuthenticationProperties(provider, redirectUrl);
        return new ChallengeResult(provider, properties);
    }

    public async Task<IActionResult> OnGetCallbackAsync(string? returnUrl, string? remoteError)
    {
        if (!string.IsNullOrEmpty(remoteError))
        {
            return Fail(SignInFailed);
        }

        var info = await signInManager.GetExternalLoginInfoAsync();
        if (info is null)
        {
            return Fail(SignInFailed);
        }

        var result = await externalSignIn.SignInAsync(info);
        var destination = !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) ? returnUrl : "/";

        switch (result.Outcome)
        {
            case ExternalLoginOutcome.SignedIn:
                LogSignedIn(logger, info.LoginProvider, result.User?.Id ?? "");
                return LocalRedirect(destination);

            case ExternalLoginOutcome.RequiresTwoFactor:
                return RedirectToPage("LoginWith2fa", new { ReturnUrl = destination, RememberMe = false });

            case ExternalLoginOutcome.ConfirmationEmailNeeded:
            case ExternalLoginOutcome.EmailNotConfirmed:
                await SendConfirmationAsync(result.User!, result.Email!);
                await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
                return RedirectToPage("RegisterConfirmation");

            case ExternalLoginOutcome.ExistingAccountNotLinked:
                if (emailThrottle.TryAcquire(result.Email!))
                {
                    await appEmailSender.SendAlreadyRegisteredAsync(
                        result.Email!,
                        Url.Page("/Account/Login", pageHandler: null, values: null, protocol: Request.Scheme)!,
                        Url.Page("/Account/ForgotPassword", pageHandler: null, values: null, protocol: Request.Scheme)!);
                }

                await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
                return RedirectToPage("RegisterConfirmation");

            case ExternalLoginOutcome.RegistrationClosed:
                return Fail("New sign-ups are closed right now.");

            case ExternalLoginOutcome.EmailNotProvided:
                return Fail("That provider did not share an email address, so we cannot create an account. Sign up with your email instead.");

            default:
                return Fail(SignInFailed);
        }
    }

    private async Task SendConfirmationAsync(ApplicationUser user, string email)
    {
        if (!emailThrottle.TryAcquire(email))
        {
            return;
        }

        var token = await userManager.GenerateEmailConfirmationTokenAsync(user);
        var link = Url.Page(
            "/Account/ConfirmEmail",
            pageHandler: null,
            values: new { userId = user.Id, code = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token)) },
            protocol: Request.Scheme)!;
        await emailSender.SendConfirmationLinkAsync(user, email, link);
    }

    private RedirectToPageResult Fail(string message)
    {
        ErrorMessage = message;
        return RedirectToPage("Login");
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "External sign in with {Provider} for user {UserId}")]
    private static partial void LogSignedIn(ILogger logger, string provider, string userId);
}
