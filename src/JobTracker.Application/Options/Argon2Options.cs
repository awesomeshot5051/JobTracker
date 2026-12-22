using System.ComponentModel.DataAnnotations;

namespace JobTracker.Application.Options;

/// <summary>
/// Cost of Argon2id, used for the password hash and for the key that wraps the vault key. Hashes and wrapped keys
/// store the settings they were made with, so changing these only affects new ones (old ones are upgraded at the next sign in).
/// The defaults follow current guidance for Argon2id (64 MiB, 3 passes). Lower them only in tests.
/// </summary>
public sealed class Argon2Options
{
    public const string SectionName = "Argon2";

    /// <summary>Memory in KiB.</summary>
    [Range(1024, 4_194_304)]
    public int MemoryKiB { get; set; } = 65_536;

    [Range(1, 20)]
    public int Iterations { get; set; } = 3;

    [Range(1, 16)]
    public int Parallelism { get; set; } = 1;
}
