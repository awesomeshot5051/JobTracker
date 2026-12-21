using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using JobTracker.Application.Options;
using Microsoft.Extensions.Options;

namespace JobTracker.Application.Email;

/// <summary>Caps how many emails the app will send to a single address, so it cannot be used to email-bomb someone.</summary>
public interface IEmailThrottle
{
    /// <summary>Returns true and records the send if the address is under its limit, otherwise false.</summary>
    bool TryAcquire(string email);
}

/// <summary>
/// In-memory sliding window per address. Keys are SHA-256 hashes so addresses are never held in memory or logs.
/// State resets on restart, which is acceptable: the per-IP rate limiter is the first line of defense.
/// </summary>
public sealed class EmailThrottle(IOptions<RateLimitOptions> options, TimeProvider clock) : IEmailThrottle
{
    private const int SweepThreshold = 10_000;
    private readonly ConcurrentDictionary<string, Queue<DateTimeOffset>> _sends = new();

    public bool TryAcquire(string email)
    {
        ArgumentNullException.ThrowIfNull(email);
        var settings = options.Value;
        var now = clock.GetUtcNow();
        var cutoff = now - TimeSpan.FromMinutes(settings.EmailWindowMinutes);
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(email.Trim().ToUpperInvariant())));

        if (_sends.Count > SweepThreshold)
        {
            Sweep(cutoff);
        }

        var queue = _sends.GetOrAdd(key, _ => new Queue<DateTimeOffset>());
        lock (queue)
        {
            while (queue.Count > 0 && queue.Peek() < cutoff)
            {
                queue.Dequeue();
            }

            if (queue.Count >= settings.EmailPerAddressLimit)
            {
                return false;
            }

            queue.Enqueue(now);
            return true;
        }
    }

    private void Sweep(DateTimeOffset cutoff)
    {
        foreach (var (key, queue) in _sends)
        {
            lock (queue)
            {
                if (queue.Count == 0 || queue.Peek() < cutoff && queue.Last() < cutoff)
                {
                    _sends.TryRemove(key, out _);
                }
            }
        }
    }
}
