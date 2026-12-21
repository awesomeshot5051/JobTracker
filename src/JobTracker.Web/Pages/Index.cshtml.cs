using JobTracker.Application.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JobTracker.Web.Pages;

public class IndexModel : PageModel
{
    /// <summary>
    /// The landing page is public, so it must never read tenant data itself. A visitor whose session completed the
    /// second factor is sent to the dashboard (a protected page). Anyone else sees the public welcome.
    /// </summary>
    public IActionResult OnGet() =>
        SecondFactorService.SessionHasSecondFactor(User) ? RedirectToPage("/Dashboard") : Page();
}
