using System.ComponentModel.DataAnnotations;
using JobTracker.Application.CustomFields;
using JobTracker.Data.Domain;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JobTracker.Web.Pages.Settings.CustomFields;

public class IndexModel(CustomFieldService customFields) : PageModel
{
    public IReadOnlyList<CustomFieldDefinition> Definitions { get; private set; } = [];

    // Bound only by the Add handler, with an explicit prefix.
    public CustomFieldInput Input { get; private set; } = new();

    [TempData]
    public string? StatusMessage { get; set; }

    public async Task OnGetAsync() => Definitions = await customFields.ListAsync();

    public async Task<IActionResult> OnPostAddAsync([Bind(Prefix = nameof(Input))] CustomFieldInput input)
    {
        Input = input ?? new CustomFieldInput();
        if (ModelState.IsValid)
        {
            try
            {
                await customFields.CreateAsync(Input);
                StatusMessage = "Field added.";
                return RedirectToPage();
            }
            catch (ValidationException ex)
            {
                ModelState.AddModelError(string.Empty, ex.Message);
            }
        }

        Definitions = await customFields.ListAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid id)
    {
        if (!await customFields.DeleteAsync(id))
        {
            return NotFound();
        }

        StatusMessage = "Field deleted.";
        return RedirectToPage();
    }
}
