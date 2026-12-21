namespace JobTracker.Application.Identity;

/// <summary>Which external sign-in schemes provide an email address the provider itself has verified.</summary>
public sealed class ExternalLoginOptions
{
    /// <summary>
    /// Schemes whose "email_verified" claim can be trusted. Microsoft and Facebook are deliberately absent: their
    /// email claim is not a proof of ownership, so accounts created through them confirm the address by email first.
    /// </summary>
    public HashSet<string> SchemesWithVerifiedEmailClaim { get; } = new(StringComparer.Ordinal)
    {
        ExternalProviders.Google,
        ExternalProviders.LinkedIn,
    };
}
