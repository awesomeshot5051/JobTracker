namespace JobTracker.Application.Email;

/// <summary>Delivers a rendered email. Implementations: Resend (production) and console (development only).</summary>
public interface IEmailTransport
{
    Task SendAsync(EmailMessageContent message, CancellationToken cancellationToken = default);
}
