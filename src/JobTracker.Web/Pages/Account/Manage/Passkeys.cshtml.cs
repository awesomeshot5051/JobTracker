using System.Buffers.Text;
using JobTracker.Application.Email;
using JobTracker.Application.Security;
using JobTracker.Data.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JobTracker.Web.Pages.Account.Manage;

/// <summary>
/// Plain [Authorize] so a brand new user (password-only session, no factor yet) can add a first passkey as their
/// second factor. Once any factor exists, a session must have proved one before it may change passkeys.
/// </summary>
public partial class PasskeysModel(
    UserManager<ApplicationUser> userManager,
    SignInManager<ApplicationUser> signInManager,
    SecondFactorService secondFactor,
    AppEmailSender emailSender,
    IEmailThrottle emailThrottle,
    ILogger<PasskeysModel> logger) : PageModel
{
    public const int MaxPasskeys = 10;

    public IList<UserPasskeyInfo> Passkeys { get; private set; } = [];

    [TempData]
    public string? StatusMessage { get; set; }

    public static string Encode(byte[] credentialId) => Base64Url.EncodeToString(credentialId);

    public async Task<IActionResult> OnGetAsync()
    {
        var (user, guard) = await GuardAsync();
        if (guard is not null)
        {
            return guard;
        }

        Passkeys = await userManager.GetPasskeysAsync(user!);
        return Page();
    }

    public async Task<IActionResult> OnPostAddAsync(string? credentialJson)
    {
        var (user, guard) = await GuardAsync();
        if (guard is not null)
        {
            return guard;
        }

        var existing = await userManager.GetPasskeysAsync(user!);
        if (existing.Count >= MaxPasskeys)
        {
            StatusMessage = "You already have the maximum number of passkeys.";
            return RedirectToPage();
        }

        if (string.IsNullOrWhiteSpace(credentialJson))
        {
            StatusMessage = "The browser did not provide a passkey.";
            return RedirectToPage();
        }

        PasskeyAttestationResult attestation;
        try
        {
            attestation = await signInManager.PerformPasskeyAttestationAsync(credentialJson);
        }
        catch (InvalidOperationException)
        {
            StatusMessage = "That passkey request expired. Please try again.";
            return RedirectToPage();
        }

        // The passkey must be user-verified to count as a second factor.
        // The ceremony must have been started for this same user, not copied in from another session.
        if (!attestation.Succeeded
            || !attestation.Passkey.IsUserVerified
            || !string.Equals(attestation.UserEntity.Id, user!.Id, StringComparison.Ordinal))
        {
            StatusMessage = "That passkey could not be added.";
            return RedirectToPage();
        }

        attestation.Passkey.Name = $"Passkey {existing.Count + 1}";
        if (!(await userManager.AddOrUpdatePasskeyAsync(user!, attestation.Passkey)).Succeeded)
        {
            StatusMessage = "That passkey could not be saved.";
            return RedirectToPage();
        }

        if (user!.Email is { } address && emailThrottle.TryAcquire(address))
        {
            await emailSender.SendSecurityNoticeAsync(address, "a passkey was added.");
        }

        LogAdded(logger, user.Id);

        if (!SecondFactorService.SessionHasSecondFactor(User))
        {
            // Creating a user-verified passkey just proved a second factor, so upgrade this session.
            var current = await HttpContext.AuthenticateAsync(IdentityConstants.ApplicationScheme);
            var properties = new AuthenticationProperties { IsPersistent = current.Properties?.IsPersistent ?? false };
            await signInManager.SignInWithClaimsAsync(user, properties, [SecondFactorService.SecondFactorClaim()]);
        }

        StatusMessage = "Passkey added. You can rename it below.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRenameAsync(string? credentialId, string? name)
    {
        var (user, guard) = await GuardAsync();
        if (guard is not null)
        {
            return guard;
        }

        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > 60 || !TryDecode(credentialId, out var id))
        {
            StatusMessage = "Enter a name of up to 60 characters.";
            return RedirectToPage();
        }

        var passkey = await userManager.GetPasskeyAsync(user!, id);
        if (passkey is null)
        {
            return NotFound();
        }

        passkey.Name = trimmed;
        await userManager.AddOrUpdatePasskeyAsync(user!, passkey);
        StatusMessage = "Passkey renamed.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDeleteAsync(string? credentialId)
    {
        var (user, guard) = await GuardAsync();
        if (guard is not null)
        {
            return guard;
        }

        if (!TryDecode(credentialId, out var id))
        {
            return BadRequest();
        }

        // Never remove the last way to sign in (the passkey itself is one of them).
        var remainingWays = (await userManager.GetPasskeysAsync(user!)).Count - 1
            + (await userManager.HasPasswordAsync(user!) ? 1 : 0)
            + (await userManager.GetLoginsAsync(user!)).Count;
        if (remainingWays <= 0)
        {
            StatusMessage = "You cannot delete your only way to sign in. Add another passkey, link an account, or set a password with 'Forgot your password' first.";
            return RedirectToPage();
        }

        var result = await userManager.RemovePasskeyAsync(user!, id);
        StatusMessage = result.Succeeded ? "Passkey deleted." : "That passkey could not be deleted.";
        if (result.Succeeded)
        {
            LogDeleted(logger, user!.Id);
        }

        return RedirectToPage();
    }

    private async Task<(ApplicationUser? User, IActionResult? Guard)> GuardAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return (null, RedirectToPage("/Account/Login"));
        }

        return await secondFactor.MayEnrollAsync(User, user)
            ? (user, null)
            : (user, RedirectToPage("SecondFactor"));
    }

    private static bool TryDecode(string? value, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        try
        {
            bytes = Base64Url.DecodeFromChars(value);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} added a passkey")]
    private static partial void LogAdded(ILogger logger, string userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} deleted a passkey")]
    private static partial void LogDeleted(ILogger logger, string userId);
}
