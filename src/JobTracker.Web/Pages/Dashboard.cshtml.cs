using JobTracker.Application.Dashboard;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JobTracker.Web.Pages;

public class DashboardModel(DashboardService dashboard) : PageModel
{
    public DashboardData? Data { get; private set; }

    public async Task OnGetAsync() => Data = await dashboard.GetAsync();
}
