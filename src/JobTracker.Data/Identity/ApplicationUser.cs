using Microsoft.AspNetCore.Identity;

namespace JobTracker.Data.Identity;

/// <summary>
/// The application's user account. Every user-owned entity added in later phases
/// carries this user's <see cref="IdentityUser{TKey}.Id"/> as its tenant key.
/// </summary>
public class ApplicationUser : IdentityUser
{
    /// <summary>When the account was created. Always stored in UTC.</summary>
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Opt-in: send a generic "you have follow-ups waiting" email. Off until the user turns it on.</summary>
    public bool FollowUpReminders { get; set; }

    /// <summary>When the last reminder was sent, so at most one goes out per day. UTC.</summary>
    public DateTimeOffset? LastReminderSentAt { get; set; }
}
