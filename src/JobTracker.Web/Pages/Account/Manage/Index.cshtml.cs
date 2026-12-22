using JobTracker.Application.Email;
using JobTracker.Data.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JobTracker.Web.Pages.Account.Manage;

public partial class IndexModel(
    SignInManager<ApplicationUser> signInManager,
    UserManager<ApplicationUser> userManager,
    AppEmailSender emailSender,
    IEmailThrottle emailThrottle,
    ILogger<IndexModel> logger) : PageModel
{
    public string Email { get; private set; } = "";

    public int RecoveryCodesLeft { get; private set; }

    public int PasskeyCount { get; private set; }

    public bool FollowUpReminders { get; private set; }

    [TempData]
    public string? StatusMessage { get; set; }

    public IReadOnlyList<string>? RecoveryCodes { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return NotFound();
        }

        await LoadAsync(user);
        return Page();
    }

    public async Task<IActionResult> OnPostRegenerateAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return NotFound();
        }

        var codes = await userManager.GenerateNewTwoFactorRecoveryCodesAsync(user, 10);
        RecoveryCodes = codes?.ToList() ?? [];
        await NotifyAsync(user, "your recovery codes were regenerated.");
        LogRecoveryRegenerated(logger, user.Id);
        await LoadAsync(user);
        return Page();
    }

    public async Task<IActionResult> OnPostResetAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return NotFound();
        }

        await userManager.SetTwoFactorEnabledAsync(user, false);
        await userManager.ResetAuthenticatorKeyAsync(user);
        // Start a fresh session without the second-factor claim, so the user must enroll before using the app again.
        await signInManager.SignInAsync(user, isPersistent: false);
        await NotifyAsync(user, "your authenticator app was reset.");
        LogAuthenticatorReset(logger, user.Id);
        return RedirectToPage("EnableAuthenticator");
    }

    public async Task<IActionResult> OnPostRemindersAsync(bool enabled)
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return NotFound();
        }

        user.FollowUpReminders = enabled;
        await userManager.UpdateAsync(user);
        StatusMessage = enabled
            ? "Follow-up reminders are on. The email only says you have follow-ups waiting."
            : "Follow-up reminders are off.";
        return RedirectToPage();
    }

    private async Task NotifyAsync(ApplicationUser user, string change)
    {
        if (user.Email is { } address && emailThrottle.TryAcquire(address))
        {
            await emailSender.SendSecurityNoticeAsync(address, change);
        }
    }

    private async Task LoadAsync(ApplicationUser user)
    {
        Email = user.Email ?? "";
        FollowUpReminders = user.FollowUpReminders;
        RecoveryCodesLeft = await userManager.CountRecoveryCodesAsync(user);
        PasskeyCount = (await userManager.GetPasskeysAsync(user)).Count;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} generated new recovery codes")]
    private static partial void LogRecoveryRegenerated(ILogger logger, string userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} reset their authenticator app")]
    private static partial void LogAuthenticatorReset(ILogger logger, string userId);
}
