using System.Collections.Concurrent;
using JobTracker.Application.Email;

namespace JobTracker.Tests.Infrastructure;

/// <summary>Collects outgoing mail in memory so tests can read confirmation and reset links.</summary>
public sealed class CapturingEmailTransport : IEmailTransport
{
    private readonly ConcurrentQueue<EmailMessageContent> _sent = new();

    public IReadOnlyCollection<EmailMessageContent> Sent => _sent.ToArray();

    public Task SendAsync(EmailMessageContent message, CancellationToken cancellationToken = default)
    {
        _sent.Enqueue(message);
        return Task.CompletedTask;
    }

    public EmailMessageContent Last(string to) =>
        _sent.Last(m => string.Equals(m.To, to, StringComparison.OrdinalIgnoreCase));
}
