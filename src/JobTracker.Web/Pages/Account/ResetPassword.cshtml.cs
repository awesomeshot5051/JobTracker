using Microsoft.AspNetCore.RateLimiting;
using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using JobTracker.Application.Vault;
using JobTracker.Data.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.WebUtilities;

namespace JobTracker.Web.Pages.Account;

/// <summary>
/// A new password cannot open data that was locked with the old one. If the account's vault is its password, the reset
/// asks for the recovery key (the vault is re-locked under the new password, nothing is lost), or for an explicit typed
/// confirmation to erase the data and start over. Nothing is changed until one of the two is given, and nobody,
/// including the site operator, can do either on the user's behalf.
/// </summary>
[EnableRateLimiting(JobTracker.Web.Infrastructure.WebHardeningExtensions.AuthPolicy)]
public partial class ResetPasswordModel(
    UserManager<ApplicationUser> userManager,
    VaultService vaults,
    VaultSessionStore vaultSessions,
    ILogger<ResetPasswordModel> logger) : PageModel
{
    public const string ErasePhrase = "ERASE MY DATA";

    private const string InvalidLink = "This reset link is invalid or has expired. Request a new one.";

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public bool Done { get; private set; }

    public IActionResult OnGet(string? code)
    {
        if (string.IsNullOrEmpty(code))
        {
            return BadRequest();
        }

        Input.Code = code;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
        {
            return Page();
        }

        string token;
        try
        {
            token = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(Input.Code));
        }
        catch (FormatException)
        {
            ModelState.AddModelError(string.Empty, InvalidLink);
            return Page();
        }

        var user = await userManager.FindByEmailAsync(Input.Email);
        if (user is null)
        {
            // Do not reveal that the account does not exist.
            Done = true;
            return Page();
        }

        // Check the link first, so the questions about the vault only ever reach someone holding a valid link.
        if (!await userManager.VerifyUserTokenAsync(user, userManager.Options.Tokens.PasswordResetTokenProvider, "ResetPassword", token))
        {
            ModelState.AddModelError(string.Empty, InvalidLink);
            return Page();
        }

        var vault = await vaults.LoadAsync(user.Id);
        byte[]? dataKey = null;
        var erase = false;
        if (vault is { TracksPassword: true })
        {
            if (!string.IsNullOrWhiteSpace(Input.RecoveryKey))
            {
                dataKey = VaultService.TryUnlockWithRecoveryKey(vault, Input.RecoveryKey);
                if (dataKey is null)
                {
                    // Counts toward the lockout, like a wrong password, so the recovery key cannot be guessed here.
                    await userManager.AccessFailedAsync(user);
                    ModelState.AddModelError(string.Empty, "That recovery key is not correct. Check it and try again. Your password has not been changed.");
                    return Page();
                }
            }
            else if (string.Equals(Input.EraseConfirmation?.Trim(), ErasePhrase, StringComparison.Ordinal))
            {
                // Erasing is irreversible, and the emailed link only proves access to the mailbox. Whoever controls the mailbox
                // must not be able to destroy the data of an account that is protected by a second factor, so that factor is
                // needed here too (an authenticator code, or one of the account's recovery codes).
                if (!await SecondFactorAcceptedAsync(user))
                {
                    await userManager.AccessFailedAsync(user);
                    ModelState.AddModelError(string.Empty,
                        "To erase your saved data, also enter a code from your authenticator app (or one of your recovery codes). Your password has not been changed.");
                    return Page();
                }

                erase = true;
            }
            else
            {
                ModelState.AddModelError(string.Empty,
                    "Your saved data is locked with your old password. Enter your recovery key to keep it, or, if you no longer have it, "
                    + $"type {ErasePhrase} to erase your saved data and start over. Your password has not been changed.");
                return Page();
            }
        }

        try
        {
            var result = await userManager.ResetPasswordAsync(user, token, Input.Password);
            if (!result.Succeeded)
            {
                foreach (var error in result.Errors)
                {
                    var message = error.Code == nameof(IdentityErrorDescriber.InvalidToken) ? InvalidLink : error.Description;
                    ModelState.AddModelError(string.Empty, message);
                }

                return Page();
            }

            // A reset signs the account out everywhere that matters, so every unlocked vault session ends too.
            vaultSessions.RemoveUser(user.Id);
            if (dataKey is not null)
            {
                if (!await vaults.ReplacePassphraseAsync(user.Id, dataKey, Input.Password, tracksPassword: true))
                {
                    LogRewrapFailed(logger, user.Id);
                }
            }
            else if (erase)
            {
                await vaults.WipeAsync(user.Id);
            }
        }
        finally
        {
            if (dataKey is not null)
            {
                CryptographicOperations.ZeroMemory(dataKey);
            }
        }

        Done = true;
        return Page();
    }

    /// <summary>True when the account has no authenticator app (nothing to ask for), or a valid code or recovery code was given.</summary>
    private async Task<bool> SecondFactorAcceptedAsync(ApplicationUser user)
    {
        if (!await userManager.GetTwoFactorEnabledAsync(user))
        {
            return true;
        }

        var code = (Input.SecondFactorCode ?? string.Empty).Replace(" ", string.Empty, StringComparison.Ordinal);
        if (code.Length == 0)
        {
            return false;
        }

        return await userManager.VerifyTwoFactorTokenAsync(user, userManager.Options.Tokens.AuthenticatorTokenProvider, code.Replace("-", string.Empty, StringComparison.Ordinal))
            || (await userManager.RedeemTwoFactorRecoveryCodeAsync(user, code)).Succeeded;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The vault of user {UserId} could not be re-locked under the new password; the recovery key still opens it")]
    private static partial void LogRewrapFailed(ILogger logger, string userId);

    public sealed class InputModel
    {
        [Required, EmailAddress, StringLength(254)]
        public string Email { get; set; } = "";

        [Required, StringLength(128, MinimumLength = 12, ErrorMessage = "The password must be 12 to 128 characters long.")]
        [DataType(DataType.Password)]
        public string Password { get; set; } = "";

        [DataType(DataType.Password)]
        [Compare(nameof(Password), ErrorMessage = "The passwords do not match.")]
        public string ConfirmPassword { get; set; } = "";

        [Required]
        public string Code { get; set; } = "";

        [StringLength(64)]
        public string? RecoveryKey { get; set; }

        [StringLength(40)]
        public string? EraseConfirmation { get; set; }

        [StringLength(32)]
        public string? SecondFactorCode { get; set; }
    }
}
