using System.ComponentModel.DataAnnotations;

namespace JobTracker.Application.Options;

/// <summary>Sender identity for outgoing mail. Bound to the "Email" configuration section.</summary>
public sealed class EmailOptions
{
    public const string SectionName = "Email";

    /// <summary>Address on a domain verified with Resend, for example noreply@example.com.</summary>
    [Required, EmailAddress, StringLength(254)]
    public string FromAddress { get; set; } = "";

    [Required, StringLength(100)]
    public string FromName { get; set; } = "JobTracker";
}
