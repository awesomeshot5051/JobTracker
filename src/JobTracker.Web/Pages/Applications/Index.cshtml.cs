using JobTracker.Application.Applications;
using JobTracker.Data.Domain;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JobTracker.Web.Pages.Applications;

public class IndexModel(JobApplicationService applications) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public string? Search { get; set; }

    [BindProperty(SupportsGet = true)]
    public ApplicationStatus? Status { get; set; }

    [BindProperty(SupportsGet = true)]
    public EmploymentType? EmploymentType { get; set; }

    [BindProperty(SupportsGet = true)]
    public WorkArrangement? WorkArrangement { get; set; }

    [BindProperty(SupportsGet = true)]
    public ApplicationSort Sort { get; set; } = ApplicationSort.Updated;

    [BindProperty(SupportsGet = true)]
    public bool Desc { get; set; } = true;

    [BindProperty(SupportsGet = true)]
    public int PageNumber { get; set; } = 1;

    [TempData]
    public string? StatusMessage { get; set; }

    public PagedResult<JobApplication> Result { get; private set; } = new([], 0, 1, JobApplicationQuery.DefaultPageSize);

    public string CurrentUrl => Request.Path + Request.QueryString;

    public static string SortLabel(ApplicationSort sort) => sort switch
    {
        ApplicationSort.Updated => "Last updated",
        ApplicationSort.Company => "Company",
        ApplicationSort.Title => "Job title",
        ApplicationSort.Status => "Status",
        ApplicationSort.DateApplied => "Date applied",
        ApplicationSort.FollowUp => "Follow-up date",
        _ => sort.ToString(),
    };

    public async Task OnGetAsync()
    {
        Result = await applications.ListAsync(new JobApplicationQuery
        {
            Search = Search?.Length > 200 ? Search[..200] : Search,
            Status = Status,
            EmploymentType = EmploymentType,
            WorkArrangement = WorkArrangement,
            Sort = Sort,
            Descending = Desc,
            Page = PageNumber,
        });
    }

    public async Task<IActionResult> OnPostStatusAsync(Guid id, ApplicationStatus status, string? returnUrl)
    {
        var changed = await applications.ChangeStatusAsync(id, status);
        StatusMessage = changed ? "Status updated." : "That application was not found.";
        return LocalRedirect(!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) ? returnUrl : "/Applications");
    }

    public string PageUrl(int page) =>
        Url.Page("/Applications/Index", new
        {
            Search,
            Status,
            EmploymentType,
            WorkArrangement,
            Sort,
            Desc,
            PageNumber = page,
        })!;
}
