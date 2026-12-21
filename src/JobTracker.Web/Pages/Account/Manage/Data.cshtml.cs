using JobTracker.Application.DataExport;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JobTracker.Web.Pages.Account.Manage;

public class DataModel(DataExportService export) : PageModel
{
    [TempData]
    public string? StatusMessage { get; set; }

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnGetDownloadAsync() =>
        File(await export.BuildZipAsync(), "application/zip", $"jobtracker-my-data-{DateTime.UtcNow:yyyy-MM-dd}.zip");
}
