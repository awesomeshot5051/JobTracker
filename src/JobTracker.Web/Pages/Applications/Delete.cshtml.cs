using JobTracker.Application.Applications;
using JobTracker.Data.Domain;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JobTracker.Web.Pages.Applications;

public class DeleteModel(JobApplicationService applications) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public Guid Id { get; set; }

    public JobApplication? Application { get; private set; }

    [TempData]
    public string? StatusMessage { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        Application = await applications.GetAsync(Id);
        return Application is null ? NotFound() : Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!await applications.DeleteAsync(Id))
        {
            return NotFound();
        }

        StatusMessage = "Application deleted.";
        return RedirectToPage("Index");
    }
}
