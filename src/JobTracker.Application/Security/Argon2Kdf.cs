using System.Security.Cryptography;
using System.Text;
using Konscious.Security.Cryptography;

namespace JobTracker.Application.Security;

/// <summary>Argon2id key derivation. Memory-hard, so guessing a password offline is slow even with the database in hand.</summary>
public static class Argon2Kdf
{
    // Each derivation can use tens of MiB, so limit how many run at once. Excess callers wait instead of exhausting memory.
    private static readonly SemaphoreSlim Gate = new(Math.Max(2, Environment.ProcessorCount));

    public static byte[] Derive(string secret, ReadOnlySpan<byte> salt, int memoryKiB, int iterations, int parallelism, int length = 32)
    {
        ArgumentException.ThrowIfNullOrEmpty(secret);
        // Compose-equivalent characters (for example a precomposed or a combining accent) must give the same key on every device.
        var bytes = Encoding.UTF8.GetBytes(secret.Normalize(NormalizationForm.FormKC));
        Gate.Wait();
        try
        {
            using var argon = new Argon2id(bytes)
            {
                Salt = salt.ToArray(),
                MemorySize = memoryKiB,
                Iterations = iterations,
                DegreeOfParallelism = parallelism,
            };
            return argon.GetBytes(length);
        }
        finally
        {
            Gate.Release();
            CryptographicOperations.ZeroMemory(bytes);
        }
    }
}
