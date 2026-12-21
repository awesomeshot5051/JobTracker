namespace JobTracker.Data.Domain;

/// <summary>Stored by name, so adding a value never renumbers existing rows. To add a status, add it here and to the status list in the UI.</summary>
public enum ApplicationStatus
{
    Saved,
    Applied,
    Screening,
    Interviewing,
    Offer,
    Accepted,
    Rejected,
    Withdrawn,
    Ghosted,
}

public enum EmploymentType
{
    FullTime,
    PartTime,
}

public enum WorkArrangement
{
    Remote,
    Hybrid,
    OnSite,
}

public enum PayPeriod
{
    Hourly,
    Yearly,
}

public enum InteractionType
{
    Email,
    Call,
    Interview,
    Message,
    Meeting,
    Note,
}
