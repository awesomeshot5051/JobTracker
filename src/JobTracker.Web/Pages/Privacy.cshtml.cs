using JobTracker.Application.Options;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace JobTracker.Web.Pages;

public class PrivacyModel(IOptions<PrivacyOptions> options) : PageModel
{
    public PrivacyOptions Settings { get; } = options.Value;

    public void OnGet()
    {
    }
}
