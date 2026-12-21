using JobTracker.Application.Applications;
using JobTracker.Data.Domain;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JobTracker.Web.Pages.Applications;

public class BoardModel(JobApplicationService applications) : PageModel
{
    public sealed record Column(ApplicationStatus Status, IReadOnlyList<JobApplication> Items);

    public IReadOnlyList<Column> Columns { get; private set; } = [];

    public bool Truncated { get; private set; }

    [TempData]
    public string? StatusMessage { get; set; }

    public async Task OnGetAsync()
    {
        var items = await applications.ListForBoardAsync();
        Truncated = items.Count >= JobApplicationService.BoardLimit;
        Columns = Enum.GetValues<ApplicationStatus>()
            .Select(status => new Column(status, items.Where(a => a.Status == status).ToList()))
            .ToList();
    }

    public async Task<IActionResult> OnPostMoveAsync(Guid id, ApplicationStatus status)
    {
        StatusMessage = await applications.ChangeStatusAsync(id, status) ? "Moved." : "That application was not found.";
        return RedirectToPage();
    }
}
