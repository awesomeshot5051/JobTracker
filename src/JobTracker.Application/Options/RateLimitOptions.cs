using System.ComponentModel.DataAnnotations;

namespace JobTracker.Application.Options;

/// <summary>Limits that blunt password guessing and email bombing. Bound to the "RateLimiting" section.</summary>
public sealed class RateLimitOptions
{
    public const string SectionName = "RateLimiting";

    /// <summary>State-changing requests (POST) to sign-in, sign-up, reset, and 2FA pages, per client IP per window.</summary>
    [Range(1, 10000)]
    public int AuthPermitLimit { get; set; } = 10;

    [Range(1, 86400)]
    public int AuthWindowSeconds { get; set; } = 60;

    /// <summary>CSV uploads (a heavier action than a sign in, but still capped), per client IP per window.</summary>
    [Range(1, 10000)]
    public int ImportPermitLimit { get; set; } = 30;

    /// <summary>All requests, per client IP per window. A broad ceiling against floods.</summary>
    [Range(1, 100000)]
    public int GlobalPermitLimit { get; set; } = 300;

    [Range(1, 86400)]
    public int GlobalWindowSeconds { get; set; } = 60;

    /// <summary>Emails of any kind sent to one address per window (stops using the app to spam someone).</summary>
    [Range(1, 1000)]
    public int EmailPerAddressLimit { get; set; } = 3;

    [Range(1, 1440)]
    public int EmailWindowMinutes { get; set; } = 60;
}
