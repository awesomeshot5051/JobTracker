using System.ComponentModel.DataAnnotations;
using JobTracker.Application.CustomFields;
using JobTracker.Data.Domain;

namespace JobTracker.Application.Applications;

/// <summary>What a user may type into the application form. Validated on the page and again in the service.</summary>
public sealed class JobApplicationInput : IValidatableObject
{
    [Required, StringLength(200)]
    public string Company { get; set; } = "";

    [Required, StringLength(200), Display(Name = "Job title")]
    public string JobTitle { get; set; } = "";

    [StringLength(2000), Display(Name = "Posting URL")]
    public string? PostingUrl { get; set; }

    [StringLength(100), Display(Name = "Source (where you found or applied)")]
    public string? Source { get; set; }

    [StringLength(200), Display(Name = "Job location")]
    public string? Location { get; set; }

    [Display(Name = "Employment type")]
    public EmploymentType EmploymentType { get; set; } = EmploymentType.FullTime;

    [Display(Name = "Work arrangement")]
    public WorkArrangement WorkArrangement { get; set; } = WorkArrangement.OnSite;

    [Range(0, 100_000_000), Display(Name = "Pay from")]
    public decimal? PayMin { get; set; }

    [Range(0, 100_000_000), Display(Name = "Pay to")]
    public decimal? PayMax { get; set; }

    [Display(Name = "Pay period")]
    public PayPeriod? PayPeriod { get; set; }

    [StringLength(3), RegularExpression("^([A-Za-z]{3})?$", ErrorMessage = "Use a 3 letter currency code such as USD."), Display(Name = "Currency")]
    public string? PayCurrency { get; set; }

    public ApplicationStatus Status { get; set; } = ApplicationStatus.Saved;

    [Display(Name = "Date applied")]
    public DateOnly? DateApplied { get; set; }

    [Display(Name = "Follow-up date")]
    public DateOnly? FollowUpDate { get; set; }

    [StringLength(10000)]
    public string? Notes { get; set; }

    /// <summary>The user's custom field values, keyed by definition id. Checked against that user's own definitions on save.</summary>
    public Dictionary<Guid, string?> CustomFields { get; set; } = [];

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!string.IsNullOrWhiteSpace(PostingUrl) && !UrlRules.IsHttpUrl(PostingUrl))
        {
            yield return new ValidationResult("Enter a web address starting with http:// or https://.", [nameof(PostingUrl)]);
        }

        if (PayMin is { } min && PayMax is { } max && min > max)
        {
            yield return new ValidationResult("The lowest pay cannot be higher than the highest.", [nameof(PayMin), nameof(PayMax)]);
        }
    }

    public static JobApplicationInput From(JobApplication a) => new()
    {
        Company = a.Company,
        JobTitle = a.JobTitle,
        PostingUrl = a.PostingUrl,
        Source = a.Source,
        Location = a.Location,
        EmploymentType = a.EmploymentType,
        WorkArrangement = a.WorkArrangement,
        PayMin = a.PayMin,
        PayMax = a.PayMax,
        PayPeriod = a.PayPeriod,
        PayCurrency = a.PayCurrency,
        Status = a.Status,
        DateApplied = a.DateApplied,
        FollowUpDate = a.FollowUpDate,
        Notes = a.Notes,
        CustomFields = CustomFieldValues.Parse(a.CustomFieldsJson).ToDictionary(kv => kv.Key, kv => (string?)kv.Value),
    };
}
