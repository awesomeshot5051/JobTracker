using System.ComponentModel.DataAnnotations;
using JobTracker.Application.Applications;
using JobTracker.Application.CustomFields;
using JobTracker.Data.Domain;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JobTracker.Web.Pages.Applications;

public class EditModel(JobApplicationService applications, CustomFieldService customFields) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public Guid Id { get; set; }

    [BindProperty]
    public JobApplicationInput Input { get; set; } = new();

    public IReadOnlyList<CustomFieldDefinition> Definitions { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync()
    {
        var application = await applications.GetAsync(Id);
        if (application is null)
        {
            return NotFound();
        }

        Definitions = await customFields.ListAsync();
        Input = JobApplicationInput.From(application);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        Definitions = await customFields.ListAsync();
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
            // The shared form prefixes its fields with "Input", and its summary shows errors recorded under that same key.
            ModelState.AddModelError(nameof(Input), ex.Message);
            return Page();
        }
    }
}
