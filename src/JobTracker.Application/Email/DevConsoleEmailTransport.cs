namespace JobTracker.Application.Email;

/// <summary>
/// Development-only transport that prints the email to the local console so confirmation and reset links
/// can be clicked without a Resend key. It writes directly to the console, not through the logging
/// pipeline, so links and tokens never reach log sinks. It is refused outside the Development environment.
/// </summary>
public sealed class DevConsoleEmailTransport : IEmailTransport
{
    public Task SendAsync(EmailMessageContent message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        Console.WriteLine("---- DEV EMAIL (not sent) ----");
        Console.WriteLine($"To: {message.To}");
        Console.WriteLine($"Subject: {message.Subject}");
        Console.WriteLine(message.TextBody);
        Console.WriteLine("------------------------------");
        return Task.CompletedTask;
    }
}
