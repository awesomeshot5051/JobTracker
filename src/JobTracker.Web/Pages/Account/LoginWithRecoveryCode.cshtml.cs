using System.ComponentModel.DataAnnotations;
using JobTracker.Data.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;

namespace JobTracker.Web.Pages.Account;

[EnableRateLimiting(Infrastructure.WebHardeningExtensions.AuthPolicy)]
public partial class LoginWithRecoveryCodeModel(SignInManager<ApplicationUser> signInManager, ILogger<LoginWithRecoveryCodeModel> logger) : PageModel
{
    [BindProperty]
    public InputModel Input { get; set; } = new();

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    public async Task<IActionResult> OnGetAsync() =>
        await signInManager.GetTwoFactorAuthenticationUserAsync() is null ? RedirectToPage("Login") : Page();

    public async Task<IActionResult> OnPostAsync()
    {
        var user = await signInManager.GetTwoFactorAuthenticationUserAsync();
        if (user is null)
        {
            return RedirectToPage("Login");
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        var code = Input.RecoveryCode.Replace(" ", string.Empty, StringComparison.Ordinal);
        var result = await signInManager.TwoFactorRecoveryCodeSignInAsync(code);
        if (result.Succeeded)
        {
            LogRecoveryUsed(logger, user.Id);
            return LocalRedirect(!string.IsNullOrEmpty(ReturnUrl) && Url.IsLocalUrl(ReturnUrl) ? ReturnUrl : "/Account/Manage");
        }

        ModelState.AddModelError(string.Empty, "That recovery code is not valid.");
        return Page();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "User {UserId} signed in with a recovery code")]
    private static partial void LogRecoveryUsed(ILogger logger, string userId);

    public sealed class InputModel
    {
        [Required, StringLength(32, MinimumLength = 8)]
        public string RecoveryCode { get; set; } = "";
    }
}
