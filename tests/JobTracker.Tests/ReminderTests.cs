using System.Net;
using JobTracker.Application.Reminders;
using JobTracker.Data.Identity;
using JobTracker.Application.Vault;
using JobTracker.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace JobTracker.Tests;

/// <summary>
/// Follow-up reminders must work with the vault locked, because nobody is signed in when they are sent, and so they can say
/// nothing about the content: they run on the dates and statuses that stay readable and never touch an encrypted column.
/// </summary>
[Collection(MariaDbCollection.Name)]
public sealed class ReminderTests(MariaDbFixture db) : IAsyncLifetime
{
    private AppFactory _factory = null!;

    public Task InitializeAsync()
    {
        _factory = new AppFactory(db.ConnectionString);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private static string Yesterday => DateTime.UtcNow.AddDays(-1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static string NextWeek => DateTime.UtcNow.AddDays(7).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static async Task AddAsync(HttpClient client, string company, string? followUp, string status = "Applied", string title = "Engineer")
    {
        var fields = new Dictionary<string, string>
        {
            ["Input.Company"] = company,
            ["Input.JobTitle"] = title,
            ["Input.Status"] = status,
            ["Input.EmploymentType"] = "FullTime",
            ["Input.WorkArrangement"] = "Remote",
            ["Input.Notes"] = "Secret notes about " + company,
        };
        if (followUp is not null)
        {
            fields["Input.FollowUpDate"] = followUp;
        }

        Assert.Equal(HttpStatusCode.Redirect, (await FormHelper.PostFormAsync(client, "/Applications/Create", fields)).StatusCode);
    }

    private static async Task SetRemindersAsync(HttpClient client, bool on) =>
        Assert.Equal(HttpStatusCode.Redirect, (await FormHelper.PostFormAsync(client, "/Account/Manage?handler=Reminders", new Dictionary<string, string> { ["enabled"] = on ? "true" : "false" }, tokenFromPath: "/Account/Manage")).StatusCode);

    private async Task LockEveryoneAsync()
    {
        // As in real life, the reminder runs in the background: no request, no cookie, no unlocked key anywhere.
        var store = _factory.Services.GetRequiredService<VaultSessionStore>();
        using var scope = _factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        foreach (var user in users.Users.ToList())
        {
            store.RemoveUser(user.Id);
        }

        await Task.CompletedTask;
    }

    private async Task<int> RunAsync()
    {
        await LockEveryoneAsync();
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<FollowUpReminders>().SendDueAsync();
    }

    private List<JobTracker.Application.Email.EmailMessageContent> RemindersTo(string email) =>
        [.. _factory.Mail.Sent.Where(m => string.Equals(m.To, email, StringComparison.OrdinalIgnoreCase) && m.Subject == FollowUpReminders.Subject)];

    private async Task<ApplicationUser> UserAsync(string email)
    {
        using var scope = _factory.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email))!;
    }

    [Fact]
    public async Task Reminders_are_off_until_the_user_turns_them_on_and_can_be_turned_off_again()
    {
        var user = await TestUsers.CreateAsync(_factory);
        Assert.False((await UserAsync(user.Email)).FollowUpReminders);
        Assert.Contains("Currently: <strong>off</strong>", await user.Client.GetStringAsync("/Account/Manage"), StringComparison.Ordinal);

        await SetRemindersAsync(user.Client, true);
        Assert.True((await UserAsync(user.Email)).FollowUpReminders);
        Assert.Contains("Currently: <strong>on</strong>", await user.Client.GetStringAsync("/Account/Manage"), StringComparison.Ordinal);

        await SetRemindersAsync(user.Client, false);
        Assert.False((await UserAsync(user.Email)).FollowUpReminders);
    }

    [Fact]
    public async Task A_due_follow_up_sends_one_email_that_says_nothing_about_the_application_even_with_the_vault_locked()
    {
        var user = await TestUsers.CreateAsync(_factory);
        await AddAsync(user.Client, "Reminder Co Qv7", Yesterday, title: "Reminder Title Qv7");
        await SetRemindersAsync(user.Client, true);

        await RunAsync();

        var mail = Assert.Single(RemindersTo(user.Email));
        Assert.Equal("You have follow-ups waiting", mail.Subject);
        foreach (var body in new[] { mail.TextBody, mail.HtmlBody, mail.Subject })
        {
            Assert.DoesNotContain("Reminder Co", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Reminder Title", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Secret notes", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Qv7", body, StringComparison.Ordinal);
        }

        Assert.Contains("https://jobs.example.test/Dashboard", mail.TextBody, StringComparison.Ordinal);
        Assert.Contains("never includes details", mail.TextBody, StringComparison.Ordinal);
        Assert.NotNull((await UserAsync(user.Email)).LastReminderSentAt);

        // Not again today.
        await RunAsync();
        Assert.Single(RemindersTo(user.Email));
    }

    [Fact]
    public async Task Nothing_is_sent_to_people_who_did_not_ask_or_have_nothing_due()
    {
        var optedOut = await TestUsers.CreateAsync(_factory);
        await AddAsync(optedOut.Client, "Quiet Co", Yesterday);

        var nothingDue = await TestUsers.CreateAsync(_factory);
        await SetRemindersAsync(nothingDue.Client, true);
        await AddAsync(nothingDue.Client, "Later Co", NextWeek);
        await AddAsync(nothingDue.Client, "No Date Co", null);

        var closed = await TestUsers.CreateAsync(_factory);
        await SetRemindersAsync(closed.Client, true);
        foreach (var status in new[] { "Rejected", "Withdrawn", "Accepted", "Ghosted" })
        {
            await AddAsync(closed.Client, "Closed Co " + status, Yesterday, status);
        }

        var dueButForeign = await TestUsers.CreateAsync(_factory);
        await SetRemindersAsync(dueButForeign.Client, true); // opted in, but its only due item belongs to nobody else

        await RunAsync();

        Assert.Empty(RemindersTo(optedOut.Email));
        Assert.Empty(RemindersTo(nothingDue.Email));
        Assert.Empty(RemindersTo(closed.Email));
        Assert.Empty(RemindersTo(dueButForeign.Email));
    }

    [Fact]
    public async Task Another_users_due_follow_up_never_triggers_my_reminder()
    {
        var mine = await TestUsers.CreateAsync(_factory);
        await SetRemindersAsync(mine.Client, true);
        var theirs = await TestUsers.CreateAsync(_factory);
        await AddAsync(theirs.Client, "Theirs Co", Yesterday);

        await RunAsync();

        Assert.Empty(RemindersTo(mine.Email));
    }

    [Fact]
    public async Task A_mail_outage_neither_crashes_the_run_nor_counts_as_sent()
    {
        var user = await TestUsers.CreateAsync(_factory);
        await AddAsync(user.Client, "Outage Co", Yesterday);
        await SetRemindersAsync(user.Client, true);

        _factory.Mail.FailSends = true;
        await RunAsync();
        _factory.Mail.FailSends = false;
        Assert.Empty(RemindersTo(user.Email));
        Assert.Null((await UserAsync(user.Email)).LastReminderSentAt);

        await RunAsync();
        Assert.Single(RemindersTo(user.Email));
    }
}
