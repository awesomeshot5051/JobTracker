namespace JobTracker.Application.Options;

/// <summary>Controls who may create an account. Bound to the "Registration" configuration section.</summary>
public sealed class RegistrationOptions
{
    public const string SectionName = "Registration";

    /// <summary>Admin kill switch. When false, the sign-up page is unavailable and no new accounts can be created.</summary>
    public bool Enabled { get; set; } = true;
}
