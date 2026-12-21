using System.ComponentModel.DataAnnotations;
using JobTracker.Application.Applications;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JobTracker.Web.Pages.Applications;

public class EditModel(JobApplicationService applications) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public Guid Id { get; set; }

    [BindProperty]
    public JobApplicationInput Input { get; set; } = new();

    public async Task<IActionResult> OnGetAsync()
    {
        var application = await applications.GetAsync(Id);
        if (application is null)
        {
            return NotFound();
        }

        Input = JobApplicationInput.From(application);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
        {
            return Page();
        }

        try
        {
            return await applications.UpdateAsync(Id, Input)
                ? RedirectToPage("Details", new { id = Id })
                : NotFound();
        }
        catch (ValidationException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            return Page();
        }
    }
}
