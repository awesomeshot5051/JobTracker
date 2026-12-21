using System.ComponentModel.DataAnnotations;
using JobTracker.Application.Applications;
using JobTracker.Application.CustomFields;
using JobTracker.Data.Domain;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JobTracker.Web.Pages.Applications;

public class DetailsModel(
    JobApplicationService applications,
    ContactService contacts,
    InteractionService interactions,
    CustomFieldService customFields) : PageModel
{
    /// <summary>The custom fields that have a value on this application, ready to show.</summary>
    public IReadOnlyList<(string Name, string Value)> CustomValues { get; private set; } = [];

    [BindProperty(SupportsGet = true)]
    public Guid Id { get; set; }

    public JobApplication? Application { get; private set; }

    // Not [BindProperty]: each handler binds only its own form (with an explicit prefix). Binding both on every
    // POST makes the binder fall back to unprefixed names and mix up the two forms' validation.
    public ContactInput Contact { get; private set; } = new();

    public InteractionFormInput Interaction { get; private set; } = new();

    [TempData]
    public string? StatusMessage { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        Application = await applications.GetAsync(Id);
        if (Application is null)
        {
            return NotFound();
        }

        await LoadCustomValuesAsync();
        return Page();
    }

    private async Task LoadCustomValuesAsync()
    {
        var values = CustomFieldValues.Parse(Application!.CustomFieldsJson);
        var definitions = await customFields.ListAsync();
        CustomValues = definitions
            .Where(d => values.ContainsKey(d.Id))
            .Select(d => (d.Name, CustomFieldValues.Display(d, values[d.Id])))
            .ToList();
    }

    public async Task<IActionResult> OnPostStatusAsync(Guid id, ApplicationStatus status)
    {
        if (!await applications.ChangeStatusAsync(id, status))
        {
            return NotFound();
        }

        StatusMessage = "Status updated.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostAddContactAsync(Guid id, [Bind(Prefix = nameof(Contact))] ContactInput contact)
    {
        Contact = contact ?? new ContactInput();
        if (ModelState.IsValid)
        {
            try
            {
                if (await contacts.AddAsync(id, Contact) is null)
                {
                    return NotFound();
                }

                StatusMessage = "Contact added.";
                return RedirectToPage(new { id });
            }
            catch (ValidationException ex)
            {
                ModelState.AddModelError(string.Empty, ex.Message);
            }
        }

        return await ReloadAsync(id);
    }

    public async Task<IActionResult> OnPostDeleteContactAsync(Guid id, Guid contactId)
    {
        if (!await contacts.DeleteAsync(id, contactId))
        {
            return NotFound();
        }

        StatusMessage = "Contact deleted.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostAddInteractionAsync(Guid id, [Bind(Prefix = nameof(Interaction))] InteractionFormInput interaction)
    {
        Interaction = interaction ?? new InteractionFormInput();
        if (ModelState.IsValid)
        {
            try
            {
                if (await interactions.AddAsync(id, Interaction.ToInput()) is null)
                {
                    return NotFound();
                }

                StatusMessage = "Added to the timeline.";
                return RedirectToPage(new { id });
            }
            catch (ValidationException ex)
            {
                ModelState.AddModelError(string.Empty, ex.Message);
            }
        }

        return await ReloadAsync(id);
    }

    public async Task<IActionResult> OnPostDeleteInteractionAsync(Guid id, Guid interactionId)
    {
        if (!await interactions.DeleteAsync(id, interactionId))
        {
            return NotFound();
        }

        StatusMessage = "Timeline entry deleted.";
        return RedirectToPage(new { id });
    }

    private async Task<IActionResult> ReloadAsync(Guid id)
    {
        Id = id;
        Application = await applications.GetAsync(id);
        if (Application is null)
        {
            return NotFound();
        }

        await LoadCustomValuesAsync();
        return Page();
    }

    /// <summary>The form posts a local date and time plus the browser's UTC offset, which this turns into an exact UTC moment.</summary>
    public sealed class InteractionFormInput
    {
        public InteractionType Type { get; set; } = InteractionType.Note;

        [Required(ErrorMessage = "Pick the date and time.")]
        public DateTime? When { get; set; }

        /// <summary>Minutes to add to local time to get UTC, as JavaScript's getTimezoneOffset reports it.</summary>
        [Range(-840, 840)]
        public int TimezoneOffsetMinutes { get; set; }

        [Required, StringLength(4000)]
        public string Summary { get; set; } = "";

        public InteractionInput ToInput()
        {
            var local = DateTime.SpecifyKind(When!.Value, DateTimeKind.Unspecified);
            var occurred = new DateTimeOffset(local, TimeSpan.FromMinutes(-TimezoneOffsetMinutes)).ToUniversalTime();
            return new InteractionInput { OccurredAt = occurred, Type = Type, Summary = Summary };
        }
    }
}
