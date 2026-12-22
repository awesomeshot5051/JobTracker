using System.ComponentModel.DataAnnotations;
using JobTracker.Application.Email;
using JobTracker.Application.Vault;
using JobTracker.Data.Identity;
using JobTracker.Web.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;

namespace JobTracker.Web.Pages.Vault;

/// <summary>
/// The last resort for an account with a separate vault passphrase: the passphrase and the recovery key are both lost,
/// so the only way forward is erasing the data. There is no administrator override and no other way in. It needs the
/// exact confirmation phrase, and the account password too when the account has one. (Accounts whose vault is their
/// password do this from the password reset page instead, where the emailed link proves ownership.)
/// </summary>
[EnableRateLimiting(WebHardeningExtensions.AuthPolicy)]
public partial class ResetModel(
    UserManager<ApplicationUser> userManager,
    SignInManager<ApplicationUser> signInManager,
    VaultService vaults,
    VaultSessionAccessor accessor,
    AppEmailSender emailSender,
    IEmailThrottle emailThrottle,
    ILogger<ResetModel> logger) : PageModel
{
    public const string ConfirmationPhrase = "ERASE MY DATA";

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public bool HasPassword { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return RedirectToPage("/Account/Login");
        }

        return await Load(user) ?? Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return RedirectToPage("/Account/Login");
        }

        if (await Load(user) is { } redirect)
        {
            return redirect;
        }

        if (!string.Equals(Input.Confirmation?.Trim(), ConfirmationPhrase, StringComparison.Ordinal))
        {
            ModelState.AddModelError(string.Empty, $"Type {ConfirmationPhrase} (in capitals) to confirm.");
            return Page();
        }

        if (HasPassword
            && (string.IsNullOrEmpty(Input.Password)
                || !(await signInManager.CheckPasswordSignInAsync(user, Input.Password, lockoutOnFailure: true)).Succeeded))
        {
            ModelState.AddModelError(string.Empty, "The password is not correct, or the account is temporarily locked.");
            return Page();
        }

        await vaults.WipeAsync(user.Id);
        accessor.Lock();
        LogErased(logger, user.Id);
        if (user.Email is { } address && emailThrottle.TryAcquire(address))
        {
            await emailSender.SendSecurityNoticeAsync(address, "your vault and all of the data in it were erased.");
        }

        return RedirectToPage("Setup");
    }

    /// <summary>Returns a redirect when this page does not apply to the account.</summary>
    private async Task<IActionResult?> Load(ApplicationUser user)
    {
        var vault = await vaults.LoadAsync(user.Id);
        if (vault is null)
        {
            return RedirectToPage("Setup");
        }

        if (vault.TracksPassword)
        {
            // The password is the vault passphrase, so this is done from the emailed reset link instead.
            return Redirect("/Account/ForgotPassword");
        }

        HasPassword = await userManager.HasPasswordAsync(user);
        return null;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "User {UserId} erased their vault and its data")]
    private static partial void LogErased(ILogger logger, string userId);

    public sealed class InputModel
    {
        [StringLength(40)]
        public string? Confirmation { get; set; }

        [DataType(DataType.Password), StringLength(128)]
        public string? Password { get; set; }
    }
}
