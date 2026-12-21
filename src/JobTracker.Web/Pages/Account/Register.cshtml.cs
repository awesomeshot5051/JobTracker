using Microsoft.AspNetCore.RateLimiting;
using System.ComponentModel.DataAnnotations;
using System.Text;
using JobTracker.Application.Email;
using JobTracker.Application.Options;
using JobTracker.Data.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;

namespace JobTracker.Web.Pages.Account;

[EnableRateLimiting(JobTracker.Web.Infrastructure.WebHardeningExtensions.AuthPolicy)]
public partial class RegisterModel(
    UserManager<ApplicationUser> userManager,
    IEmailSender<ApplicationUser> emailSender,
    AppEmailSender appEmailSender,
    IEmailThrottle emailThrottle,
    IOptions<RegistrationOptions> registration,
    ILogger<RegisterModel> logger) : PageModel
{
    [BindProperty]
    public InputModel Input { get; set; } = new();

    public IActionResult OnGet() => registration.Value.Enabled ? Page() : NotFound();

    public async Task<IActionResult> OnPostAsync()
    {
        if (!registration.Value.Enabled)
        {
            return NotFound();
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        var user = new ApplicationUser { UserName = Input.Email, Email = Input.Email, CreatedAt = DateTimeOffset.UtcNow };
        var result = await userManager.CreateAsync(user, Input.Password);

        if (result.Succeeded)
        {
            var token = await userManager.GenerateEmailConfirmationTokenAsync(user);
            var link = Url.Page(
                "/Account/ConfirmEmail",
                pageHandler: null,
                values: new { userId = user.Id, code = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token)) },
                protocol: Request.Scheme)!;
            if (emailThrottle.TryAcquire(Input.Email))
            {
                await emailSender.SendConfirmationLinkAsync(user, Input.Email, link);
            }

            LogCreated(logger, user.Id);
            return RedirectToPage("RegisterConfirmation");
        }

        var duplicate = result.Errors.Any(e => e.Code is nameof(IdentityErrorDescriber.DuplicateEmail)
                                                    or nameof(IdentityErrorDescriber.DuplicateUserName));
        if (duplicate)
        {
            // Do not reveal that the address is taken. Tell the owner by email and show the normal confirmation page.
            if (emailThrottle.TryAcquire(Input.Email))
            {
                await appEmailSender.SendAlreadyRegisteredAsync(
                    Input.Email,
                    Url.Page("/Account/Login", pageHandler: null, values: null, protocol: Request.Scheme)!,
                    Url.Page("/Account/ForgotPassword", pageHandler: null, values: null, protocol: Request.Scheme)!);
            }

            return RedirectToPage("RegisterConfirmation");
        }

        foreach (var error in result.Errors)
        {
            ModelState.AddModelError("Input.Password", error.Description);
        }

        return Page();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Account created for user {UserId}")]
    private static partial void LogCreated(ILogger logger, string userId);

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
    }
}
