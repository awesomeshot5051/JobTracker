using JobTracker.Data.Identity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JobTracker.Web.Pages.Account.Manage;

/// <summary>Requires a full session (second factor done), so a stolen password alone cannot link someone else's account.</summary>
public partial class ExternalLoginsModel(
    UserManager<ApplicationUser> userManager,
    SignInManager<ApplicationUser> signInManager,
    IDataProtectionProvider dataProtection,
    ILogger<ExternalLoginsModel> logger) : PageModel
{
    private static readonly TimeSpan LinkTokenLifetime = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Starting a link is a plain GET (a POST would have its redirect to the provider blocked by the form-action
    /// policy). This short-lived token, tied to the signed-in user, stops another site from starting it for them.
    /// </summary>
    public string LinkToken { get; private set; } = "";

    public IList<UserLoginInfo> CurrentLogins { get; private set; } = [];

    public IList<AuthenticationScheme> AvailableProviders { get; private set; } = [];

    [TempData]
    public string? StatusMessage { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return NotFound();
        }

        LinkToken = CreateLinkProtector().Protect(await userManager.GetUserIdAsync(user), LinkTokenLifetime);
        await LoadAsync(user);
        return Page();
    }

    public async Task<IActionResult> OnGetLinkAsync(string? provider, string? token)
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return NotFound();
        }

        if (!IsValidLinkToken(token, await userManager.GetUserIdAsync(user)))
        {
            StatusMessage = "That link request expired. Please try again from this page.";
            return RedirectToPage();
        }

        var schemes = await signInManager.GetExternalAuthenticationSchemesAsync();
        if (string.IsNullOrEmpty(provider) || !schemes.Any(s => string.Equals(s.Name, provider, StringComparison.Ordinal)))
        {
            StatusMessage = "That provider is not available.";
            return RedirectToPage();
        }

        // Start from a clean external cookie, and bind the flow to this user so the callback can verify it.
        await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
        var redirectUrl = Url.Page("./ExternalLogins", pageHandler: "LinkCallback");
        var properties = signInManager.ConfigureExternalAuthenticationProperties(provider, redirectUrl, await userManager.GetUserIdAsync(user));
        return new ChallengeResult(provider, properties);
    }

    public async Task<IActionResult> OnGetLinkCallbackAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return NotFound();
        }

        var info = await signInManager.GetExternalLoginInfoAsync(await userManager.GetUserIdAsync(user));
        await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
        if (info is null)
        {
            StatusMessage = "That account could not be linked. Please try again.";
            return RedirectToPage();
        }

        var result = await userManager.AddLoginAsync(user, info);
        if (result.Succeeded)
        {
            LogLinked(logger, user.Id, info.LoginProvider);
        }

        StatusMessage = result.Succeeded ? "Account linked." : "That account is already linked to a user, or could not be linked.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRemoveAsync(string? loginProvider, string? providerKey)
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return NotFound();
        }

        if (string.IsNullOrEmpty(loginProvider) || string.IsNullOrEmpty(providerKey))
        {
            return BadRequest();
        }

        // Never remove the last way to sign in.
        var logins = await userManager.GetLoginsAsync(user);
        var otherWays = logins.Count - 1
            + (await userManager.HasPasswordAsync(user) ? 1 : 0)
            + (await userManager.GetPasskeysAsync(user)).Count;
        if (otherWays <= 0)
        {
            StatusMessage = "You cannot remove your only way to sign in. Add a passkey, or set a password with 'Forgot your password' first.";
            return RedirectToPage();
        }

        var result = await userManager.RemoveLoginAsync(user, loginProvider, providerKey);
        if (result.Succeeded)
        {
            // The security stamp changed. Keep this session (and its second-factor claim) alive.
            await signInManager.RefreshSignInAsync(user);
            LogUnlinked(logger, user.Id, loginProvider);
        }

        StatusMessage = result.Succeeded ? "Account removed." : "That account could not be removed.";
        return RedirectToPage();
    }

    private ITimeLimitedDataProtector CreateLinkProtector() =>
        dataProtection.CreateProtector("JobTracker.ExternalLogins.Link").ToTimeLimitedDataProtector();

    private bool IsValidLinkToken(string? token, string userId)
    {
        if (string.IsNullOrEmpty(token))
        {
            return false;
        }

        try
        {
            return string.Equals(CreateLinkProtector().Unprotect(token), userId, StringComparison.Ordinal);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return false;
        }
    }

    private async Task LoadAsync(ApplicationUser user)
    {
        CurrentLogins = await userManager.GetLoginsAsync(user);
        var schemes = await signInManager.GetExternalAuthenticationSchemesAsync();
        AvailableProviders = schemes
            .Where(s => CurrentLogins.All(l => !string.Equals(l.LoginProvider, s.Name, StringComparison.Ordinal)))
            .ToList();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} linked {Provider}")]
    private static partial void LogLinked(ILogger logger, string userId, string provider);

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} removed {Provider}")]
    private static partial void LogUnlinked(ILogger logger, string userId, string provider);
}
