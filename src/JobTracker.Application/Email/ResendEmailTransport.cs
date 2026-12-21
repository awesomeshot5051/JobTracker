using JobTracker.Application.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Resend;

namespace JobTracker.Application.Email;

/// <summary>Sends mail through the Resend API. Logs only that a send happened, never the recipient, links, or tokens.</summary>
public sealed partial class ResendEmailTransport(
    IResend resend,
    IOptions<EmailOptions> options,
    ILogger<ResendEmailTransport> logger) : IEmailTransport
{
    public async Task SendAsync(EmailMessageContent message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        var from = options.Value;

        var email = new EmailMessage
        {
            From = $"{from.FromName} <{from.FromAddress}>",
            Subject = message.Subject,
            HtmlBody = message.HtmlBody,
            TextBody = message.TextBody,
        };
        email.To.Add(message.To);

        await resend.EmailSendAsync(email, cancellationToken);
        LogSent(logger, message.Subject);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Email sent: {Subject}")]
    private static partial void LogSent(ILogger logger, string subject);
}
