namespace JobTracker.Application.Options;

/// <summary>Facts the privacy page states about this particular installation. All optional.</summary>
public sealed class PrivacyOptions
{
    public const string SectionName = "Privacy";

    /// <summary>Where users can reach the operator about their data.</summary>
    public string? ContactEmail { get; set; }

    /// <summary>
    /// How many days database backups are kept. Shown on the privacy page, because deleting an account removes the
    /// live data immediately but older backups keep a copy (encrypted, like everything else) until they expire.
    /// </summary>
    public int? BackupRetentionDays { get; set; }

    /// <summary>The address of the source code the operator runs, if different from the project's own.</summary>
    public string? SourceCodeUrl { get; set; }
}
