namespace JobTracker.Application.Options;

public sealed class PasswordSecurityOptions
{
    public const string SectionName = "PasswordSecurity";

    /// <summary>
    /// Reject passwords found in known data breaches (Have I Been Pwned "Pwned Passwords"). Only the first five
    /// characters of the password's SHA-1 hash leave the server (k-anonymity), never the password. If the service is
    /// unreachable the check is skipped, so an outage there cannot block sign-ups.
    /// </summary>
    public bool BreachCheckEnabled { get; set; } = true;
}
