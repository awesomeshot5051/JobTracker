using System.ComponentModel.DataAnnotations;
using JobTracker.Application.Applications;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JobTracker.Web.Pages.Applications;

public class CreateModel(JobApplicationService applications) : PageModel
{
    [BindProperty]
    public JobApplicationInput Input { get; set; } = new();

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
        {
            return Page();
        }

        try
        {
            var created = await applications.CreateAsync(Input);
            return RedirectToPage("Details", new { id = created.Id });
        }
        catch (ValidationException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            return Page();
        }
    }
}
