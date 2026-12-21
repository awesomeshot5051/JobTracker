namespace JobTracker.Data.Domain;

public class JobApplication : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string UserId { get; set; } = "";

    public string Company { get; set; } = "";

    public string JobTitle { get; set; } = "";

    public string? PostingUrl { get; set; }

    /// <summary>Where it was found or applied: LinkedIn, Indeed, company site, referral, and so on.</summary>
    public string? Source { get; set; }

    /// <summary>City, region, or "Remote". Separate from <see cref="Source"/>.</summary>
    public string? Location { get; set; }

    public EmploymentType EmploymentType { get; set; } = EmploymentType.FullTime;

    public WorkArrangement WorkArrangement { get; set; } = WorkArrangement.OnSite;

    public decimal? PayMin { get; set; }

    public decimal? PayMax { get; set; }

    public PayPeriod? PayPeriod { get; set; }

    /// <summary>ISO 4217 code such as USD.</summary>
    public string? PayCurrency { get; set; }

    public ApplicationStatus Status { get; set; } = ApplicationStatus.Saved;

    public DateOnly? DateApplied { get; set; }

    public DateOnly? FollowUpDate { get; set; }

    public string? Notes { get; set; }

    /// <summary>
    /// Values of the user's custom fields as a JSON object of definition id to text value, or null when none are set.
    /// Parse and write it through the application layer's CustomFieldValues helper, which validates it.
    /// </summary>
    public string? CustomFieldsJson { get; set; }

    /// <summary>All timestamps are UTC.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public DateTimeOffset StatusChangedAt { get; set; }

    public List<Contact> Contacts { get; set; } = [];

    public List<Interaction> Interactions { get; set; } = [];
}
