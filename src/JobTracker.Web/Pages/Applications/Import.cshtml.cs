using System.ComponentModel.DataAnnotations;
using JobTracker.Application.Applications;
using JobTracker.Application.CustomFields;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;

namespace JobTracker.Web.Pages.Applications;

[RequestSizeLimit(ApplicationCsv.MaxBytes + 200_000)]
[EnableRateLimiting(Infrastructure.WebHardeningExtensions.ImportPolicy)]
public class ImportModel(JobApplicationService applications, CustomFieldService customFields) : PageModel
{
    public IReadOnlyList<string> CustomFieldNames { get; private set; } = [];

    public IReadOnlyList<string> Errors { get; private set; } = [];

    public IReadOnlyList<string> IgnoredColumns { get; private set; } = [];

    [TempData]
    public string? StatusMessage { get; set; }

    public async Task OnGetAsync() => CustomFieldNames = (await customFields.ListAsync()).Select(d => d.Name).ToList();

    public async Task<IActionResult> OnPostAsync(IFormFile? file)
    {
        var definitions = await customFields.ListAsync();
        CustomFieldNames = definitions.Select(d => d.Name).ToList();

        if (file is null || file.Length == 0)
        {
            Errors = ["Choose a CSV file first."];
            return Page();
        }

        if (file.Length > ApplicationCsv.MaxBytes)
        {
            Errors = [$"That file is larger than {ApplicationCsv.MaxBytes / (1024 * 1024)} MB."];
            return Page();
        }

        string text;
        using (var reader = new StreamReader(file.OpenReadStream(), System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
        {
            text = await reader.ReadToEndAsync();
        }

        if (text.Contains('\0', StringComparison.Ordinal))
        {
            Errors = ["That does not look like a CSV text file."];
            return Page();
        }

        var parsed = ApplicationCsv.Parse(text, definitions);
        IgnoredColumns = parsed.IgnoredColumns;
        if (parsed.Errors.Count > 0)
        {
            Errors = parsed.Errors;
            return Page();
        }

        try
        {
            var count = await applications.ImportAsync(parsed.Rows.Select(r => r.Input).ToList());
            StatusMessage = $"Imported {count} {(count == 1 ? "application" : "applications")}.";
            return RedirectToPage("Index");
        }
        catch (ValidationException ex)
        {
            Errors = [ex.Message];
            return Page();
        }
    }
}
