using System.ComponentModel.DataAnnotations;
using System.Text;
using JobTracker.Application.Email;
using JobTracker.Data.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;

namespace JobTracker.Web.Pages.Account.Manage;

/// <summary>
/// Deleting the user row removes everything they own: the tenant tables reference the user with ON DELETE CASCADE.
/// It needs a full session plus proof that the person at the keyboard is the owner: the password again when the
/// account has one, otherwise a link sent to the account's email address. A left-open browser alone cannot delete it.
/// </summary>
[EnableRateLimiting(Infrastructure.WebHardeningExtensions.AuthPolicy)]
public partial class DeleteAccountModel(
    UserManager<ApplicationUser> userManager,
    SignInManager<ApplicationUser> signInManager,
    AppEmailSender emailSender,
    IEmailThrottle emailThrottle,
    ILogger<DeleteAccountModel> logger) : PageModel
{
    private const string TokenPurpose = "DeleteAccount";

    public bool HasPassword { get; private set; }

    public bool RequiresEmailLink => !HasPassword;

    public bool LinkSent { get; private set; }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public async Task<IActionResult> OnGetAsync(string? token)
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return NotFound();
        }

        HasPassword = await userManager.HasPasswordAsync(user);
        Input.Token = token;
        return Page();
    }

    public async Task<IActionResult> OnPostSendLinkAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return NotFound();
        }

        HasPassword = await userManager.HasPasswordAsync(user);
        if (HasPassword)
        {
            return RedirectToPage();
        }

        if (user.Email is { } address && emailThrottle.TryAcquire(address))
        {
            var token = await userManager.GenerateUserTokenAsync(user, TokenOptions.DefaultProvider, TokenPurpose);
            var link = Url.Page(
                "/Account/Manage/DeleteAccount",
                pageHandler: null,
                values: new { token = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token)) },
                protocol: Request.Scheme)!;
            await emailSender.SendAccountDeletionLinkAsync(address, link);
        }

        LinkSent = true;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return NotFound();
        }

        HasPassword = await userManager.HasPasswordAsync(user);
        if (!string.Equals(Input.Confirmation?.Trim(), "DELETE", StringComparison.Ordinal))
        {
            ModelState.AddModelError(string.Empty, "Type DELETE (in capitals) to confirm.");
            return Page();
        }

        if (HasPassword)
        {
            var check = await signInManager.CheckPasswordSignInAsync(user, Input.Password ?? "", lockoutOnFailure: true);
            if (!check.Succeeded)
            {
                ModelState.AddModelError(string.Empty, "The password is not correct, or the account is temporarily locked.");
                return Page();
            }
        }
        else if (!await IsValidEmailTokenAsync(user, Input.Token))
        {
            ModelState.AddModelError(string.Empty, "That confirmation link is not valid or has expired. Request a new one.");
            Input.Token = null;
            return Page();
        }

        var email = user.Email;
        var userId = user.Id;
        var result = await userManager.DeleteAsync(user);
        if (!result.Succeeded)
        {
            ModelState.AddModelError(string.Empty, "The account could not be deleted. Please try again.");
            return Page();
        }

        await signInManager.SignOutAsync();
        LogDeleted(logger, userId);

        // The account is already gone, so a mail problem must not turn this into an error page.
        try
        {
            if (email is not null && emailThrottle.TryAcquire(email))
            {
                await emailSender.SendSecurityNoticeAsync(email, "your account and all of its data were deleted.");
            }
        }
#pragma warning disable CA1031 // Any failure to send the courtesy notice is logged and ignored.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogNoticeFailed(logger, ex, userId);
        }

        return RedirectToPage("/Account/Deleted");
    }

    private async Task<bool> IsValidEmailTokenAsync(ApplicationUser user, string? encoded)
    {
        if (string.IsNullOrEmpty(encoded))
        {
            return false;
        }

        try
        {
            var token = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(encoded));
            return await userManager.VerifyUserTokenAsync(user, TokenOptions.DefaultProvider, TokenPurpose, token);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} deleted their account")]
    private static partial void LogDeleted(ILogger logger, string userId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not send the account deleted notice for user {UserId}")]
    private static partial void LogNoticeFailed(ILogger logger, Exception exception, string userId);

    public sealed class InputModel
    {
        [DataType(DataType.Password), StringLength(128)]
        public string? Password { get; set; }

        [Required, StringLength(10)]
        public string? Confirmation { get; set; }

        /// <summary>The emailed link's token, for accounts without a password.</summary>
        [StringLength(1000)]
        public string? Token { get; set; }
    }
}
