using System.ComponentModel.DataAnnotations;
using JobTracker.Application.CustomFields;
using JobTracker.Data.Domain;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JobTracker.Web.Pages.Settings.CustomFields;

public class EditModel(CustomFieldService customFields) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public Guid Id { get; set; }

    [BindProperty]
    public CustomFieldInput Input { get; set; } = new();

    public string TypeName => Input.Type.ToString();

    public bool IsSelect => Input.Type == CustomFieldType.Select;

    public async Task<IActionResult> OnGetAsync()
    {
        var definition = await customFields.GetAsync(Id);
        if (definition is null)
        {
            return NotFound();
        }

        Input = ToInput(definition);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        // The type is fixed by the definition, never taken from the form.
        var definition = await customFields.GetAsync(Id);
        if (definition is null)
        {
            return NotFound();
        }

        Input.Type = definition.Type;
        ModelState.Clear();
        if (!TryValidateModel(Input, nameof(Input)))
        {
            return Page();
        }

        try
        {
            return await customFields.UpdateAsync(Id, Input) ? RedirectToPage("Index") : NotFound();
        }
        catch (ValidationException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            return Page();
        }
    }

    private static CustomFieldInput ToInput(CustomFieldDefinition definition) => new()
    {
        Name = definition.Name,
        Type = definition.Type,
        Options = string.Join('\n', CustomFieldValues.ParseOptions(definition.OptionsJson)),
    };
}
