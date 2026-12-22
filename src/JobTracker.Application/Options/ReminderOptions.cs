using System.ComponentModel.DataAnnotations;

namespace JobTracker.Application.Options;

/// <summary>Follow-up reminder emails (opt-in per user). Bound to the "Reminders" section.</summary>
public sealed class ReminderOptions
{
    public const string SectionName = "Reminders";

    /// <summary>Master switch for the background sender.</summary>
    public bool Enabled { get; set; } = true;

    [Range(1, 1440)]
    public int CheckIntervalMinutes { get; set; } = 60;

    /// <summary>Public address of the site (for example https://jobs.example.com), used for the link in the email. Without it the email has no link.</summary>
    [Url]
    public string? SiteUrl { get; set; }
}
