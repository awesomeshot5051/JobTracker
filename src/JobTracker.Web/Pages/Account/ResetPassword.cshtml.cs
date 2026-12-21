using Microsoft.AspNetCore.RateLimiting;
using System.ComponentModel.DataAnnotations;
using System.Text;
using JobTracker.Data.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.WebUtilities;

namespace JobTracker.Web.Pages.Account;

[EnableRateLimiting(JobTracker.Web.Infrastructure.WebHardeningExtensions.AuthPolicy)]
public class ResetPasswordModel(UserManager<ApplicationUser> userManager) : PageModel
{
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

        var result = await userManager.ResetPasswordAsync(user, token, Input.Password);
        if (result.Succeeded)
        {
            Done = true;
            return Page();
        }

        foreach (var error in result.Errors)
        {
            var message = error.Code == nameof(IdentityErrorDescriber.InvalidToken) ? InvalidLink : error.Description;
            ModelState.AddModelError(string.Empty, message);
        }

        return Page();
    }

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
    }
}
