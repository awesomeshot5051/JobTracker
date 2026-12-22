using System.Buffers.Text;
using System.Security.Cryptography;
using JobTracker.Application.Options;
using Microsoft.Extensions.Options;

namespace JobTracker.Application.Vault;

/// <summary>
/// Holds the unlocked data keys of signed-in users, in server memory only. They are never written to the database,
/// disk, logs, or a cookie: the browser holds only a random session id that is useless without this process.
/// A restart, a sign out, an idle timeout, or a password reset removes them, and the user unlocks again.
/// </summary>
public sealed class VaultSessionStore(IOptions<VaultOptions> options, TimeProvider clock)
{
    private const int MaxSessionsPerUser = 10;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    private sealed class Entry
    {
        public required string UserId { get; init; }

        public byte[]? DataKey { get; set; }

        public PendingVaultChange? Pending { get; set; }

        public DateTimeOffset LastUsed { get; set; }

        public DateTimeOffset? RecoveredAt { get; set; }
    }

    /// <summary>Stores an unlocked key and returns the new session id. The key is copied.</summary>
    public string Unlock(string userId, ReadOnlySpan<byte> dataKey, bool viaRecoveryKey = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(userId);
        var now = clock.GetUtcNow();
        var id = NewId();
        lock (_gate)
        {
            Sweep(now);
            Trim(userId);
            _entries[id] = new Entry { UserId = userId, DataKey = dataKey.ToArray(), LastUsed = now, RecoveredAt = viaRecoveryKey ? now : null };
        }

        return id;
    }

    /// <summary>Unlocks an existing session (one that so far held only a pending setup).</summary>
    public bool Unlock(string? sessionId, string userId, ReadOnlySpan<byte> dataKey)
    {
        lock (_gate)
        {
            if (!TryEntry(sessionId, userId, out var entry))
            {
                return false;
            }

            // Copy first: the key being stored is usually the pending setup's own array, which Clear wipes.
            var copy = dataKey.ToArray();
            Clear(entry);
            entry.DataKey = copy;
            return true;
        }
    }

    /// <summary>The unlocked key for this session and user, as a copy the caller must clear. Null when locked, expired, or someone else's.</summary>
    public byte[]? GetKey(string? sessionId, string userId)
    {
        lock (_gate)
        {
            return TryEntry(sessionId, userId, out var entry) && entry.DataKey is { } key ? (byte[])key.Clone() : null;
        }
    }

    /// <summary>True when the vault was just opened with the recovery key, which allows setting a new passphrase without the old one.</summary>
    public bool RecentlyRecovered(string? sessionId, string userId)
    {
        lock (_gate)
        {
            return TryEntry(sessionId, userId, out var entry)
                && entry.RecoveredAt is { } at
                && clock.GetUtcNow() - at < TimeSpan.FromMinutes(15);
        }
    }

    public void MarkRecovered(string? sessionId, string userId)
    {
        lock (_gate)
        {
            if (TryEntry(sessionId, userId, out var entry))
            {
                entry.RecoveredAt = clock.GetUtcNow();
            }
        }
    }

    /// <summary>Remembers a prepared change under the session (creating a locked session if there is none yet). Returns the session id.</summary>
    public string SetPending(string? sessionId, string userId, PendingVaultChange pending)
    {
        ArgumentNullException.ThrowIfNull(pending);
        var now = clock.GetUtcNow();
        lock (_gate)
        {
            Sweep(now);
            if (!TryEntry(sessionId, userId, out var entry))
            {
                Trim(userId);
                sessionId = NewId();
                entry = new Entry { UserId = userId, LastUsed = now };
                _entries[sessionId] = entry;
            }

            entry.Pending?.Dispose();
            entry.Pending = pending;
            return sessionId!;
        }
    }

    public PendingVaultChange? GetPending(string? sessionId, string userId)
    {
        lock (_gate)
        {
            if (!TryEntry(sessionId, userId, out var entry) || entry.Pending is not { } pending)
            {
                return null;
            }

            if (clock.GetUtcNow() - pending.CreatedAt > TimeSpan.FromMinutes(options.Value.PendingMinutes))
            {
                pending.Dispose();
                entry.Pending = null;
                return null;
            }

            return pending;
        }
    }

    public void ClearPending(string? sessionId, string userId)
    {
        lock (_gate)
        {
            if (TryEntry(sessionId, userId, out var entry))
            {
                entry.Pending?.Dispose();
                entry.Pending = null;
            }
        }
    }

    /// <summary>Locks one session: its key is wiped from memory.</summary>
    public void Remove(string? sessionId)
    {
        if (sessionId is null)
        {
            return;
        }

        lock (_gate)
        {
            if (_entries.Remove(sessionId, out var entry))
            {
                Clear(entry);
            }
        }
    }

    /// <summary>Locks every session of a user (password reset, wipe, account deletion).</summary>
    public void RemoveUser(string userId)
    {
        lock (_gate)
        {
            foreach (var id in _entries.Where(e => e.Value.UserId == userId).Select(e => e.Key).ToList())
            {
                Clear(_entries[id]);
                _entries.Remove(id);
            }
        }
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    private bool TryEntry(string? sessionId, string userId, out Entry entry)
    {
        entry = null!;
        if (string.IsNullOrEmpty(sessionId) || !_entries.TryGetValue(sessionId, out var found))
        {
            return false;
        }

        var now = clock.GetUtcNow();
        if (!string.Equals(found.UserId, userId, StringComparison.Ordinal))
        {
            return false;
        }

        if (now - found.LastUsed > TimeSpan.FromMinutes(options.Value.IdleTimeoutMinutes))
        {
            Clear(found);
            _entries.Remove(sessionId);
            return false;
        }

        found.LastUsed = now;
        entry = found;
        return true;
    }

    private void Sweep(DateTimeOffset now)
    {
        var idle = TimeSpan.FromMinutes(options.Value.IdleTimeoutMinutes);
        foreach (var id in _entries.Where(e => now - e.Value.LastUsed > idle).Select(e => e.Key).ToList())
        {
            Clear(_entries[id]);
            _entries.Remove(id);
        }
    }

    private void Trim(string userId)
    {
        var mine = _entries.Where(e => e.Value.UserId == userId).OrderBy(e => e.Value.LastUsed).Select(e => e.Key).ToList();
        foreach (var id in mine.Take(Math.Max(0, mine.Count - MaxSessionsPerUser + 1)))
        {
            Clear(_entries[id]);
            _entries.Remove(id);
        }
    }

    private static void Clear(Entry entry)
    {
        if (entry.DataKey is not null)
        {
            CryptographicOperations.ZeroMemory(entry.DataKey);
            entry.DataKey = null;
        }

        entry.Pending?.Dispose();
        entry.Pending = null;
    }

    private static string NewId() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
}
