using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using JobTracker.Application.Vault;
using JobTracker.Data.Identity;
using JobTracker.Web.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;

namespace JobTracker.Web.Pages.Vault;

/// <summary>
/// Shown after signing in without a password, after a server restart, or after the idle timeout. Wrong attempts count
/// toward the same lockout as wrong passwords, so the unlock page cannot be used to guess a passphrase quickly.
/// </summary>
[EnableRateLimiting(WebHardeningExtensions.AuthPolicy)]
public class UnlockModel(
    UserManager<ApplicationUser> userManager,
    SignInManager<ApplicationUser> signInManager,
    VaultService vaults,
    VaultSessionStore store,
    VaultSessionAccessor accessor) : PageModel
{
    private const string Failure = "That did not unlock your vault, or the account is temporarily locked.";

    [BindProperty]
    public InputModel Input { get; set; } = new();

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    public bool TracksPassword { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return RedirectToPage("/Account/Login");
        }

        var vault = await vaults.LoadAsync(user.Id);
        if (vault is null)
        {
            return RedirectToPage("Setup", new { ReturnUrl });
        }

        if (accessor.IsUnlocked(user.Id))
        {
            return LocalRedirect(Destination());
        }

        TracksPassword = vault.TracksPassword;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return RedirectToPage("/Account/Login");
        }

        var vault = await vaults.LoadAsync(user.Id);
        if (vault is null)
        {
            return RedirectToPage("Setup", new { ReturnUrl });
        }

        TracksPassword = vault.TracksPassword;
        if (await userManager.IsLockedOutAsync(user) || string.IsNullOrEmpty(Input.Secret))
        {
            ModelState.AddModelError(string.Empty, Failure);
            return Page();
        }

        byte[]? key = null;
        if (vault.TracksPassword)
        {
            // The vault passphrase is the account password: check it the usual way (with lockout), then open the vault.
            if ((await signInManager.CheckPasswordSignInAsync(user, Input.Secret, lockoutOnFailure: true)).Succeeded)
            {
                key = VaultService.TryUnlock(vault, Input.Secret);
            }
        }
        else
        {
            key = VaultService.TryUnlock(vault, Input.Secret);
            if (key is null)
            {
                await userManager.AccessFailedAsync(user);
            }
        }

        return await FinishAsync(user, key, viaRecoveryKey: false);
    }

    public async Task<IActionResult> OnPostRecoveryAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return RedirectToPage("/Account/Login");
        }

        var vault = await vaults.LoadAsync(user.Id);
        if (vault is null)
        {
            return RedirectToPage("Setup", new { ReturnUrl });
        }

        TracksPassword = vault.TracksPassword;
        if (await userManager.IsLockedOutAsync(user))
        {
            ModelState.AddModelError(string.Empty, Failure);
            return Page();
        }

        var key = VaultService.TryUnlockWithRecoveryKey(vault, Input.RecoveryKey);
        if (key is null)
        {
            await userManager.AccessFailedAsync(user);
        }

        return await FinishAsync(user, key, viaRecoveryKey: true);
    }

    private async Task<IActionResult> FinishAsync(ApplicationUser user, byte[]? key, bool viaRecoveryKey)
    {
        if (key is null)
        {
            ModelState.AddModelError(string.Empty, Failure);
            return Page();
        }

        try
        {
            accessor.Attach(store.Unlock(user.Id, key, viaRecoveryKey));
            await userManager.ResetAccessFailedCountAsync(user);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        // After a recovery-key unlock with a separate passphrase, the natural next step is choosing a new one.
        return viaRecoveryKey && !TracksPassword
            ? RedirectToPage("Manage", pageHandler: null, fragment: "passphrase")
            : LocalRedirect(Destination());
    }

    private string Destination() => !string.IsNullOrEmpty(ReturnUrl) && Url.IsLocalUrl(ReturnUrl) ? ReturnUrl : "/Dashboard";

    public sealed class InputModel
    {
        [DataType(DataType.Password), StringLength(128)]
        public string? Secret { get; set; }

        [StringLength(64)]
        public string? RecoveryKey { get; set; }
    }
}
