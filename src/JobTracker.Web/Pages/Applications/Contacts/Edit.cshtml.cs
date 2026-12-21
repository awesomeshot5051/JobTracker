using System.ComponentModel.DataAnnotations;
using JobTracker.Application.Applications;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JobTracker.Web.Pages.Applications.Contacts;

public class EditModel(ContactService contacts) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public Guid ApplicationId { get; set; }

    [BindProperty(SupportsGet = true)]
    public Guid Id { get; set; }

    [BindProperty]
    public ContactInput Input { get; set; } = new();

    public async Task<IActionResult> OnGetAsync()
    {
        var contact = await contacts.GetAsync(ApplicationId, Id);
        if (contact is null)
        {
            return NotFound();
        }

        Input = ContactInput.From(contact);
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
            return await contacts.UpdateAsync(ApplicationId, Id, Input)
                ? RedirectToPage("/Applications/Details", new { id = ApplicationId })
                : NotFound();
        }
        catch (ValidationException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            return Page();
        }
    }
}
