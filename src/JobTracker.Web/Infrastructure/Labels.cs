using JobTracker.Data.Domain;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace JobTracker.Web.Infrastructure;

/// <summary>Human readable names for the enums, and select lists built from them.</summary>
public static class Labels
{
    public static string Of(ApplicationStatus value) => value.ToString();

    public static string Of(EmploymentType value) => value == EmploymentType.FullTime ? "Full-time" : "Part-time";

    public static string Of(WorkArrangement value) => value switch
    {
        WorkArrangement.OnSite => "On-site",
        _ => value.ToString(),
    };

    public static string Of(PayPeriod value) => value == PayPeriod.Hourly ? "per hour" : "per year";

    public static string Of(InteractionType value) => value.ToString();

    public static IEnumerable<SelectListItem> Statuses(ApplicationStatus? selected = null) =>
        Enum.GetValues<ApplicationStatus>().Select(v => new SelectListItem(Of(v), v.ToString(), v == selected));

    public static IEnumerable<SelectListItem> EmploymentTypes(EmploymentType? selected = null) =>
        Enum.GetValues<EmploymentType>().Select(v => new SelectListItem(Of(v), v.ToString(), v == selected));

    public static IEnumerable<SelectListItem> WorkArrangements(WorkArrangement? selected = null) =>
        Enum.GetValues<WorkArrangement>().Select(v => new SelectListItem(Of(v), v.ToString(), v == selected));

    public static IEnumerable<SelectListItem> PayPeriods(PayPeriod? selected = null) =>
        Enum.GetValues<PayPeriod>().Select(v => new SelectListItem(Of(v), v.ToString(), v == selected));

    public static IEnumerable<SelectListItem> InteractionTypes(InteractionType? selected = null) =>
        Enum.GetValues<InteractionType>().Select(v => new SelectListItem(Of(v), v.ToString(), v == selected));

    /// <summary>The CSS class for a status badge.</summary>
    public static string BadgeClass(ApplicationStatus status) => status switch
    {
        ApplicationStatus.Offer or ApplicationStatus.Accepted => "badge badge-good",
        ApplicationStatus.Rejected or ApplicationStatus.Ghosted or ApplicationStatus.Withdrawn => "badge badge-bad",
        ApplicationStatus.Interviewing or ApplicationStatus.Screening => "badge badge-active",
        _ => "badge",
    };

    public static string? SafeLink(string? url) =>
        url is not null && JobTracker.Application.Applications.UrlRules.IsHttpUrl(url) ? url : null;
}
