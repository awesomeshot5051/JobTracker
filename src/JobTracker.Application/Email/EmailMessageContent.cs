namespace JobTracker.Application.Email;

/// <summary>A fully rendered outgoing email.</summary>
public sealed record EmailMessageContent(string To, string Subject, string HtmlBody, string TextBody);
