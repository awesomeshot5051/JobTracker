using JobTracker.Data.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JobTracker.Web.Pages.Account;

public class LogoutModel(SignInManager<ApplicationUser> signInManager, JobTracker.Web.Infrastructure.VaultSessionAccessor vault) : PageModel
{
    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        vault.Lock();
        await signInManager.SignOutAsync();
        return RedirectToPage("/Index");
    }
}
