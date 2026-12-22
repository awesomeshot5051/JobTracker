using System.ComponentModel.DataAnnotations;

namespace JobTracker.Application.Options;

public sealed class VaultOptions
{
    public const string SectionName = "Vault";

    /// <summary>
    /// How long an unlocked vault stays unlocked without activity. After that, or after the server restarts, the user
    /// enters their password or vault passphrase again.
    /// </summary>
    [Range(1, 7 * 24 * 60)]
    public int IdleTimeoutMinutes { get; set; } = 8 * 60;

    /// <summary>How long a half-finished setup (recovery key shown, not yet confirmed) is kept in memory.</summary>
    [Range(1, 24 * 60)]
    public int PendingMinutes { get; set; } = 30;
}
