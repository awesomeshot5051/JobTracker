using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using JobTracker.Application.Email;
using JobTracker.Application.Vault;
using JobTracker.Data.Domain;
using JobTracker.Data.Identity;
using JobTracker.Web.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;

namespace JobTracker.Web.Pages.Vault;

/// <summary>Lock the vault now, make a new recovery key, or change a separate vault passphrase.</summary>
[EnableRateLimiting(WebHardeningExtensions.AuthPolicy)]
public class ManageModel(
    UserManager<ApplicationUser> userManager,
    SignInManager<ApplicationUser> signInManager,
    VaultService vaults,
    VaultSessionStore store,
    VaultSessionAccessor accessor,
    AppEmailSender emailSender,
    IEmailThrottle emailThrottle) : PageModel
{
    [BindProperty]
    public InputModel Input { get; set; } = new();

    [TempData]
    public string? StatusMessage { get; set; }

    public UserVault? Vault { get; private set; }

    /// <summary>A new recovery key waiting to be confirmed.</summary>
    public string? NewRecoveryKeyText { get; private set; }

    public bool CanSkipCurrentPassphrase { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return RedirectToPage("/Account/Login");
        }

        Vault = await vaults.LoadAsync(user.Id);
        if (Vault is null)
        {
            return RedirectToPage("Setup");
        }

        Load(user.Id);
        return Page();
    }

    public IActionResult OnPostLock()
    {
        accessor.Lock();
        return RedirectToPage("Unlock");
    }

    /// <summary>Re-checks the password or passphrase, then prepares a new recovery key. The old one keeps working until the new one is confirmed.</summary>
    public async Task<IActionResult> OnPostNewKeyAsync()
    {
        var (user, vault, key) = await ReauthenticateAsync(Input.Current);
        if (user is null || vault is null)
        {
            return RedirectToPage("/Account/Login");
        }

        Vault = vault;
        Load(user.Id);
        if (key is null)
        {
            ModelState.AddModelError(string.Empty, "That is not correct, or the account is temporarily locked.");
            return Page();
        }

        try
        {
            var pending = vaults.PrepareNewRecoveryKey(user.Id, key);
            accessor.Attach(store.SetPending(accessor.SessionId, user.Id, pending));
            NewRecoveryKeyText = pending.RecoveryKeyText;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        return Page();
    }

    public async Task<IActionResult> OnPostConfirmNewKeyAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return RedirectToPage("/Account/Login");
        }

        Vault = await vaults.LoadAsync(user.Id);
        if (Vault is null)
        {
            return RedirectToPage("Setup");
        }

        Load(user.Id);
        var pending = store.GetPending(accessor.SessionId, user.Id);
        if (pending is not { Kind: PendingVaultChangeKind.NewRecoveryKey })
        {
            ModelState.AddModelError(string.Empty, "That request expired. Start again.");
            return Page();
        }

        var typed = RecoveryKey.TryParse(Input.RecoveryKey);
        var expected = RecoveryKey.TryParse(pending.RecoveryKeyText);
        if (typed is null || expected is null || !CryptographicOperations.FixedTimeEquals(typed, expected))
        {
            NewRecoveryKeyText = pending.RecoveryKeyText;
            ModelState.AddModelError(string.Empty, "That does not match the new recovery key shown above.");
            return Page();
        }

        await vaults.CommitNewRecoveryKeyAsync(pending);
        store.ClearPending(accessor.SessionId, user.Id);
        await NotifyAsync(user, "a new vault recovery key was created. The old one no longer works.");
        StatusMessage = "Your new recovery key is saved. The old one no longer works.";
        return RedirectToPage();
    }

    /// <summary>Changes a separate vault passphrase. Accounts whose vault is their password change it by resetting the password.</summary>
    public async Task<IActionResult> OnPostPassphraseAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return RedirectToPage("/Account/Login");
        }

        Vault = await vaults.LoadAsync(user.Id);
        if (Vault is null)
        {
            return RedirectToPage("Setup");
        }

        Load(user.Id);
        if (Vault.TracksPassword)
        {
            return RedirectToPage();
        }

        // Right after opening the vault with the recovery key the old passphrase is, by definition, not known.
        var skipCurrent = CanSkipCurrentPassphrase;
        var key = skipCurrent ? accessor.GetKey(user.Id) : (await ReauthenticateAsync(Input.Current)).Key;
        if (key is null)
        {
            ModelState.AddModelError(string.Empty, "The current passphrase is not correct, or the account is temporarily locked.");
            return Page();
        }

        try
        {
            if (!string.Equals(Input.NewPassphrase, Input.ConfirmPassphrase, StringComparison.Ordinal))
            {
                ModelState.AddModelError(string.Empty, "The two new passphrases do not match.");
                return Page();
            }

            if (await vaults.ValidatePassphraseAsync(Input.NewPassphrase) is { } problem)
            {
                ModelState.AddModelError(string.Empty, problem);
                return Page();
            }

            await vaults.ReplacePassphraseAsync(user.Id, key, Input.NewPassphrase!, tracksPassword: false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        await NotifyAsync(user, "your vault passphrase was changed.");
        StatusMessage = "Your vault passphrase was changed.";
        return RedirectToPage();
    }

    private void Load(string userId) => CanSkipCurrentPassphrase = store.RecentlyRecovered(accessor.SessionId, userId);

    /// <summary>Verifies the current password (or passphrase) and returns the opened key, or a null key when it is wrong.</summary>
    private async Task<(ApplicationUser? User, UserVault? Vault, byte[]? Key)> ReauthenticateAsync(string? secret)
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return (null, null, null);
        }

        var vault = await vaults.LoadAsync(user.Id);
        if (vault is null || string.IsNullOrEmpty(secret) || await userManager.IsLockedOutAsync(user))
        {
            return (user, vault, null);
        }

        byte[]? key = null;
        if (vault.TracksPassword)
        {
            if ((await signInManager.CheckPasswordSignInAsync(user, secret, lockoutOnFailure: true)).Succeeded)
            {
                key = VaultService.TryUnlock(vault, secret);
            }
        }
        else
        {
            key = VaultService.TryUnlock(vault, secret);
            if (key is null)
            {
                await userManager.AccessFailedAsync(user);
            }
        }

        return (user, vault, key);
    }

    private async Task NotifyAsync(ApplicationUser user, string change)
    {
        if (user.Email is { } address && emailThrottle.TryAcquire(address))
        {
            await emailSender.SendSecurityNoticeAsync(address, change);
        }
    }

    public sealed class InputModel
    {
        [DataType(DataType.Password), StringLength(128)]
        public string? Current { get; set; }

        [DataType(DataType.Password), StringLength(128)]
        public string? NewPassphrase { get; set; }

        [DataType(DataType.Password), StringLength(128)]
        public string? ConfirmPassphrase { get; set; }

        [StringLength(64)]
        public string? RecoveryKey { get; set; }
    }
}
