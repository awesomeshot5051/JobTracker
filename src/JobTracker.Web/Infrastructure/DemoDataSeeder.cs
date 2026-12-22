using JobTracker.Application.Applications;
using JobTracker.Application.CustomFields;
using JobTracker.Application.Vault;
using JobTracker.Data;
using JobTracker.Data.Domain;
using JobTracker.Data.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace JobTracker.Web.Infrastructure;

/// <summary>
/// "dotnet run --project src/JobTracker.Web -- --seed-demo": fills a LOCAL development database with a demo user and
/// sample applications. It refuses to run in any other environment, uses a fresh random password each time (printed
/// once, never stored in source), and never touches an existing demo account.
/// </summary>
public static class DemoDataSeeder
{
    public const string DemoEmail = "demo@example.test";

    private sealed class FixedUser(string id) : ICurrentUser
    {
        public string? UserId { get; } = id;
    }

    public static async Task<int> RunAsync(IServiceProvider services, IHostEnvironment environment, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(output);

        if (!environment.IsDevelopment())
        {
            await output.WriteLineAsync("Refusing to seed demo data: this command only runs in the Development environment.");
            return 2;
        }

        await using var scope = services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        if (await users.FindByEmailAsync(DemoEmail) is not null)
        {
            await output.WriteLineAsync($"The demo account {DemoEmail} already exists. Delete it first (Security, Your data) to seed again.");
            return 0;
        }

        var password = RandomPassword();
        var user = new ApplicationUser { UserName = DemoEmail, Email = DemoEmail, EmailConfirmed = true, CreatedAt = DateTimeOffset.UtcNow };
        IdentityResult created;
        try
        {
            created = await users.CreateAsync(user, password);
        }
        catch (Exception ex) when (ex is System.Data.Common.DbException or DbUpdateException or InvalidOperationException)
        {
            await output.WriteLineAsync("Could not reach the database tables. Create them first by applying the scripts in db/ (see docs/migrations.md). " + ex.GetType().Name);
            return 1;
        }

        if (!created.Succeeded)
        {
            await output.WriteLineAsync("Could not create the demo user: " + string.Join("; ", created.Errors.Select(e => e.Description)));
            return 1;
        }

        try
        {
            return await SeedAsync(scope.ServiceProvider, user, password, output);
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            // Do not leave a half-filled account whose password was never shown. Deleting the user removes it all.
            await users.DeleteAsync(user);
            await output.WriteLineAsync("Seeding failed and was undone, so you can run it again: " + ex.GetType().Name + ": " + ex.Message);
            return 1;
        }
    }

    private static async Task<int> SeedAsync(IServiceProvider provider, ApplicationUser user, string password, TextWriter output)
    {
        // The demo account gets a real vault, like any account: its data is encrypted with a key that the password opens.
        var vaults = provider.GetRequiredService<VaultService>();
        using var setup = vaults.PrepareSetup(user.Id, password, tracksPassword: true);
        await vaults.CommitSetupAsync(setup);

        var options = provider.GetRequiredService<DbContextOptions<ApplicationDbContext>>();
        await using var db = new ApplicationDbContext(options, new FixedUser(user.Id), new FixedVaultKeyProvider(user.Id, setup.DataKey!));
        var current = new FixedUser(user.Id);
        var clock = TimeProvider.System;
        var fields = new CustomFieldService(db, current, clock);
        var applications = new JobApplicationService(db, current, clock);
        var contacts = new ContactService(db, current, clock);
        var interactions = new InteractionService(db, current, clock);

        var visa = await fields.CreateAsync(new CustomFieldInput { Name = "Visa sponsorship", Type = CustomFieldType.Checkbox });
        var team = await fields.CreateAsync(new CustomFieldInput { Name = "Team size", Type = CustomFieldType.Number });

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var samples = new (string Company, string Title, ApplicationStatus Status, string Source, string Where, WorkArrangement Mode, int AppliedDaysAgo, int? FollowUpInDays, string? Visa, string? Team)[]
        {
            ("Northwind Labs", "Backend Engineer", ApplicationStatus.Interviewing, "LinkedIn", "Austin, TX", WorkArrangement.Hybrid, 12, -2, "true", "8"),
            ("Contoso Health", "Platform Engineer", ApplicationStatus.Screening, "Company website", "Remote", WorkArrangement.Remote, 7, 1, "false", "14"),
            ("Fabrikam Retail", "Full Stack Developer", ApplicationStatus.Applied, "Indeed", "Denver, CO", WorkArrangement.OnSite, 5, 3, null, null),
            ("Tailspin Toys", "QA Automation Engineer", ApplicationStatus.Offer, "Referral", "Remote", WorkArrangement.Remote, 30, null, "true", "5"),
            ("Adventure Works", "DevOps Engineer", ApplicationStatus.Rejected, "LinkedIn", "Seattle, WA", WorkArrangement.Hybrid, 40, null, "false", null),
            ("Wingtip Software", "Junior Developer", ApplicationStatus.Applied, "Job fair", "Chicago, IL", WorkArrangement.OnSite, 3, -5, null, "20"),
            ("Litware Systems", "Data Engineer", ApplicationStatus.Ghosted, "Indeed", "Remote", WorkArrangement.Remote, 55, null, null, null),
            ("Proseware", "Support Engineer", ApplicationStatus.Saved, "Recruiter", "Boston, MA", WorkArrangement.Hybrid, 0, 6, null, null),
            ("Lucerne Publishing", "Web Developer", ApplicationStatus.Withdrawn, "Company website", "Portland, OR", WorkArrangement.Remote, 21, null, "false", "3"),
            ("Margie's Travel", "Mobile Developer", ApplicationStatus.Screening, "LinkedIn", "Miami, FL", WorkArrangement.Hybrid, 9, 0, "true", "11"),
            ("Trey Research", "Security Analyst", ApplicationStatus.Accepted, "Referral", "Remote", WorkArrangement.Remote, 70, null, "true", "9"),
            ("Blue Yonder Airlines", "Site Reliability Engineer", ApplicationStatus.Interviewing, "Recruiter", "Dallas, TX", WorkArrangement.OnSite, 15, 2, "false", "25"),
        };

        var index = 0;
        foreach (var s in samples)
        {
            index++;
            var input = new JobApplicationInput
            {
                Company = s.Company,
                JobTitle = s.Title,
                Status = s.Status,
                Source = s.Source,
                Location = s.Where,
                WorkArrangement = s.Mode,
                EmploymentType = index % 5 == 0 ? EmploymentType.PartTime : EmploymentType.FullTime,
                PostingUrl = $"https://jobs.example.test/{index}",
                DateApplied = s.Status == ApplicationStatus.Saved ? null : today.AddDays(-s.AppliedDaysAgo),
                FollowUpDate = s.FollowUpInDays is { } days ? today.AddDays(days) : null,
                PayMin = 70_000 + (index * 3_000),
                PayMax = 95_000 + (index * 3_000),
                PayPeriod = PayPeriod.Yearly,
                PayCurrency = "USD",
                Notes = "Demo data. Replace with your own.",
            };
            if (s.Visa is not null)
            {
                input.CustomFields[visa.Id] = s.Visa;
            }

            if (s.Team is not null)
            {
                input.CustomFields[team.Id] = s.Team;
            }

            var application = await applications.CreateAsync(input);
            if (s.Status is not (ApplicationStatus.Saved or ApplicationStatus.Applied))
            {
                await contacts.AddAsync(application.Id, new ContactInput { Name = $"Alex Recruiter {index}", Role = "Recruiter", Email = $"alex{index}@example.test" });
                await interactions.AddAsync(application.Id, new InteractionInput
                {
                    Type = s.Status == ApplicationStatus.Interviewing ? InteractionType.Interview : InteractionType.Call,
                    OccurredAt = DateTimeOffset.UtcNow.AddDays(-Math.Max(1, s.AppliedDaysAgo / 2)),
                    Summary = "Demo timeline entry.",
                });
            }
        }

        await output.WriteLineAsync("Demo data created.");
        await output.WriteLineAsync($"  Email:    {DemoEmail}");
        await output.WriteLineAsync($"  Password: {password}");
        await output.WriteLineAsync($"  Recovery key (for the vault): {setup.RecoveryKeyText}");
        await output.WriteLineAsync("This password is random and shown only now. Sign in, then set up the required second step (an authenticator app or a passkey).");
        return 0;
    }

    private static string RandomPassword()
    {
        const string alphabet = "abcdefghjkmnpqrstuvwxyzABCDEFGHJKMNPQRSTUVWXYZ23456789";
        return new string(Enumerable.Range(0, 24).Select(_ => alphabet[System.Security.Cryptography.RandomNumberGenerator.GetInt32(alphabet.Length)]).ToArray());
    }
}
