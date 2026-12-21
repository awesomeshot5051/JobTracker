using System.Net;
using JobTracker.Data.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;

namespace JobTracker.Application.Email;

/// <summary>
/// Renders the account emails (confirmation, password reset, duplicate sign-up notice) and hands them
/// to an <see cref="IEmailTransport"/>. All dynamic values are HTML-encoded in the HTML body.
/// </summary>
public sealed partial class AppEmailSender(IEmailTransport transport, ILogger<AppEmailSender> logger) : IEmailSender<ApplicationUser>
{
    public Task SendConfirmationLinkAsync(ApplicationUser user, string email, string confirmationLink) =>
        Send(email,
            "Confirm your JobTracker email",
            "Welcome to JobTracker. Confirm your email address to finish creating your account.",
            "Confirm email",
            confirmationLink,
            "If you did not create this account you can ignore this message.");

    public Task SendPasswordResetLinkAsync(ApplicationUser user, string email, string resetLink) =>
        Send(email,
            "Reset your JobTracker password",
            "We received a request to reset your password.",
            "Reset password",
            resetLink,
            "If you did not ask for this you can ignore this message. Your password will not change.");

    public Task SendPasswordResetCodeAsync(ApplicationUser user, string email, string resetCode) =>
        Send(email,
            "Your JobTracker password reset code",
            $"Your password reset code is: {resetCode}",
            null,
            null,
            "If you did not ask for this you can ignore this message.");

    /// <summary>
    /// Sent when someone tries to register an email that already has an account. The sign-up page looks
    /// identical either way, so the page itself never reveals whether an account exists.
    /// </summary>
    public Task SendAlreadyRegisteredAsync(string email, string signInUrl, string resetUrl) =>
        Send(email,
            "Someone tried to sign up with your email",
            $"Someone tried to create a JobTracker account with this email address, but you already have one. " +
            $"Sign in at {signInUrl} or reset your password at {resetUrl}.",
            null,
            null,
            "If this was not you, no action is needed.");

    /// <summary>Tells the account owner that a sign-in factor was added or changed, so a takeover cannot go unnoticed.</summary>
    public async Task SendSecurityNoticeAsync(string email, string change)
    {
        // A courtesy notice must never break the action it describes (the change has already happened).
        try
        {
            await Send(email,
                "Security change on your JobTracker account",
                $"A change was made to your account: {change}",
                null,
                null,
                "If this was you, no action is needed. If it was not, reset your password right away and review your security settings.");
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogNoticeFailed(logger, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A security notice email could not be sent")]
    private static partial void LogNoticeFailed(ILogger logger, Exception exception);

    /// <summary>The emailed confirmation step for deleting an account that has no password to re-enter.</summary>
    public Task SendAccountDeletionLinkAsync(string email, string deletionLink) =>
        Send(email,
            "Confirm deleting your JobTracker account",
            "Someone asked to permanently delete your JobTracker account and all of its data.",
            "Continue deleting my account",
            deletionLink,
            "If this was not you, do not open the link. Your account is safe and nothing was deleted.");

    private Task Send(string to, string subject, string intro, string? buttonText, string? link, string footer)
    {
        var textBody = link is null
            ? $"{intro}\n\n{footer}\n"
            : $"{intro}\n\n{buttonText}: {link}\n\n{footer}\n";

        var htmlBody = "<p>" + WebUtility.HtmlEncode(intro) + "</p>"
            + (link is null
                ? ""
                : $"<p><a href=\"{WebUtility.HtmlEncode(link)}\">{WebUtility.HtmlEncode(buttonText)}</a></p>"
                  + $"<p>If the button does not work, copy this address into your browser:<br>{WebUtility.HtmlEncode(link)}</p>")
            + "<p>" + WebUtility.HtmlEncode(footer) + "</p>";

        return transport.SendAsync(new EmailMessageContent(to, subject, htmlBody, textBody));
    }
}
