using System.Net;
using JobTracker.Application.Dashboard;
using JobTracker.Application.Email;
using JobTracker.Application.Options;
using JobTracker.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace JobTracker.Application.Reminders;

/// <summary>
/// Sends a generic reminder to users who opted in and have a follow-up due. It works from the columns that stay readable
/// (follow-up date and status) and never touches an encrypted column, so it needs no key and the email cannot name a
/// company, role, or contact. It says only that follow-ups are waiting. At most one reminder per user per day.
/// </summary>
public sealed partial class FollowUpReminders(
    ApplicationDbContext db,
    DbContextOptions<ApplicationDbContext> dbOptions,
    IEmailTransport transport,
    IOptions<ReminderOptions> options,
    TimeProvider clock,
    ILogger<FollowUpReminders> logger)
{
    public const string Subject = "You have follow-ups waiting";

    /// <summary>Checks everyone once and sends what is due. Returns how many emails were sent.</summary>
    public async Task<int> SendDueAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var startOfToday = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        var closed = DashboardService.ClosedStatuses;

        var candidates = await db.Users
            .Where(u => u.FollowUpReminders && u.EmailConfirmed && u.Email != null
                        && (u.LastReminderSentAt == null || u.LastReminderSentAt < startOfToday))
            .ToListAsync(cancellationToken);

        var sent = 0;
        foreach (var user in candidates)
        {
            // Only the plain date and status columns are read, so no key is needed and nothing is decrypted.
            await using var asUser = ApplicationDbContext.ForUser(dbOptions, user.Id);
            var due = await asUser.JobApplications.AnyAsync(
                a => a.UserId == user.Id && a.FollowUpDate != null && a.FollowUpDate <= today && !closed.Contains(a.Status),
                cancellationToken);
            if (!due)
            {
                continue;
            }

            try
            {
                await transport.SendAsync(Render(user.Email!), cancellationToken);
                user.LastReminderSentAt = now;
                await db.SaveChangesAsync(cancellationToken);
                sent++;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
#pragma warning disable CA1031
            catch (Exception ex)
#pragma warning restore CA1031
            {
                // One failed send must not stop the rest, and nothing about the user goes in the log.
                LogSendFailed(logger, ex.GetType().Name);
            }
        }

        return sent;
    }

    private EmailMessageContent Render(string to)
    {
        var link = options.Value.SiteUrl is { Length: > 0 } site ? site.TrimEnd('/') + "/Dashboard" : null;
        const string intro = "You have follow-ups waiting in JobTracker.";
        const string footer = "You get this because you turned on follow-up reminders. You can turn them off in your account settings. This message never includes details from your applications.";
        var text = link is null ? $"{intro}\n\nSign in to see them.\n\n{footer}\n" : $"{intro}\n\nSee them here: {link}\n\n{footer}\n";
        var html = "<p>" + WebUtility.HtmlEncode(intro) + "</p>"
            + (link is null ? "<p>Sign in to see them.</p>" : $"<p><a href=\"{WebUtility.HtmlEncode(link)}\">Open my dashboard</a></p>")
            + "<p>" + WebUtility.HtmlEncode(footer) + "</p>";
        return new EmailMessageContent(to, Subject, html, text);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A follow-up reminder could not be sent ({Reason})")]
    private static partial void LogSendFailed(ILogger logger, string reason);
}

/// <summary>Runs <see cref="FollowUpReminders"/> on a timer.</summary>
public sealed partial class FollowUpReminderWorker(
    IServiceScopeFactory scopes,
    IOptions<ReminderOptions> options,
    ILogger<FollowUpReminderWorker> logger) : Microsoft.Extensions.Hosting.BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            return;
        }

        var interval = TimeSpan.FromMinutes(options.Value.CheckIntervalMinutes);
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<FollowUpReminders>().SendDueAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LogRunFailed(logger, ex.GetType().Name);
                }

                await Task.Delay(interval, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The reminder run failed ({Reason})")]
    private static partial void LogRunFailed(ILogger logger, string reason);
}
