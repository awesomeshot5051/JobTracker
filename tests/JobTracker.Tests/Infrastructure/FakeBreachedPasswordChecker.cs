using System.Collections.Concurrent;
using JobTracker.Application.Security;

namespace JobTracker.Tests.Infrastructure;

/// <summary>The breach service without the network: only the passwords a test adds count as breached.</summary>
public sealed class FakeBreachedPasswordChecker : IBreachedPasswordChecker
{
    public ConcurrentDictionary<string, bool> Breached { get; } = new(StringComparer.Ordinal);

    public Task<bool> IsBreachedAsync(string password, CancellationToken cancellationToken = default) =>
        Task.FromResult(Breached.ContainsKey(password));
}
