using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Security.Cryptography;
using JobTracker.Application.Vault;
using JobTracker.Data.Identity;
using JobTracker.Web.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace JobTracker.Web.Pages.Vault;

/// <summary>
/// First sign in with a new (or pre-encryption) account. Step 1 asks for the password or a new vault passphrase and creates
/// the keys in memory. Step 2 shows the recovery key and does not store anything until the user types it back, so a
/// vault never exists without its owner having been shown how to recover it.
/// </summary>
[EnableRateLimiting(WebHardeningExtensions.AuthPolicy)]
public class SetupModel(
    UserManager<ApplicationUser> userManager,
    SignInManager<ApplicationUser> signInManager,
    VaultService vaults,
    VaultSessionStore store,
    VaultSessionAccessor accessor) : PageModel
{
    [BindProperty]
    public InputModel Input { get; set; } = new();

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    public bool HasPassword { get; private set; }

    /// <summary>Set when step 1 is done: the recovery key waiting to be confirmed.</summary>
    public string? RecoveryKeyText { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return RedirectToPage("/Account/Login");
        }

        if (await vaults.LoadAsync(user.Id) is not null)
        {
            return LocalRedirect(Destination());
        }

        HasPassword = await userManager.HasPasswordAsync(user);
        RecoveryKeyText = PendingFor(user.Id)?.RecoveryKeyText;
        return Page();
    }

    /// <summary>Step 1.</summary>
    public async Task<IActionResult> OnPostAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return RedirectToPage("/Account/Login");
        }

        if (await vaults.LoadAsync(user.Id) is not null)
        {
            return LocalRedirect(Destination());
        }

        HasPassword = await userManager.HasPasswordAsync(user);
        string passphrase;
        if (HasPassword)
        {
            if (string.IsNullOrEmpty(Input.Password)
                || !(await signInManager.CheckPasswordSignInAsync(user, Input.Password, lockoutOnFailure: true)).Succeeded)
            {
                ModelState.AddModelError(string.Empty, "The password is not correct, or the account is temporarily locked.");
                return Page();
            }

            passphrase = Input.Password;
        }
        else
        {
            if (!string.Equals(Input.Passphrase, Input.ConfirmPassphrase, StringComparison.Ordinal))
            {
                ModelState.AddModelError(string.Empty, "The two passphrases do not match.");
                return Page();
            }

            if (await vaults.ValidatePassphraseAsync(Input.Passphrase) is { } problem)
            {
                ModelState.AddModelError(string.Empty, problem);
                return Page();
            }

            passphrase = Input.Passphrase!;
        }

        var pending = vaults.PrepareSetup(user.Id, passphrase, tracksPassword: HasPassword);
        accessor.Attach(store.SetPending(accessor.SessionId, user.Id, pending));
        RecoveryKeyText = pending.RecoveryKeyText;
        Input = new InputModel();
        return Page();
    }

    /// <summary>Step 2: the user types the recovery key back.</summary>
    public async Task<IActionResult> OnPostConfirmAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return RedirectToPage("/Account/Login");
        }

        HasPassword = await userManager.HasPasswordAsync(user);
        var pending = PendingFor(user.Id);
        if (pending is null)
        {
            // Expired, the server restarted, or the page was opened twice. Nothing was stored, so just start again.
            return RedirectToPage(new { ReturnUrl });
        }

        var typed = RecoveryKey.TryParse(Input.RecoveryKey);
        var expected = RecoveryKey.TryParse(pending.RecoveryKeyText);
        if (typed is null || expected is null || !CryptographicOperations.FixedTimeEquals(typed, expected))
        {
            RecoveryKeyText = pending.RecoveryKeyText;
            ModelState.AddModelError(string.Empty, "That does not match the recovery key shown above. Check it character by character.");
            return Page();
        }

        try
        {
            await vaults.CommitSetupAsync(pending);
        }
        catch (DbUpdateException)
        {
            // Two tabs finished setup at once. The other one won; this one just unlocks.
            store.ClearPending(accessor.SessionId, user.Id);
            return RedirectToPage("Unlock", new { ReturnUrl });
        }

        store.Unlock(accessor.SessionId, user.Id, pending.DataKey!);
        store.ClearPending(accessor.SessionId, user.Id);
        return LocalRedirect(Destination());
    }

    private PendingVaultChange? PendingFor(string userId) =>
        store.GetPending(accessor.SessionId, userId) is { Kind: PendingVaultChangeKind.Setup } pending ? pending : null;

    private string Destination() => !string.IsNullOrEmpty(ReturnUrl) && Url.IsLocalUrl(ReturnUrl) ? ReturnUrl : "/Dashboard";

    public sealed class InputModel
    {
        [DataType(DataType.Password), StringLength(128)]
        public string? Password { get; set; }

        [DataType(DataType.Password), StringLength(128)]
        public string? Passphrase { get; set; }

        [DataType(DataType.Password), StringLength(128)]
        public string? ConfirmPassphrase { get; set; }

        [StringLength(64)]
        public string? RecoveryKey { get; set; }
    }
}
