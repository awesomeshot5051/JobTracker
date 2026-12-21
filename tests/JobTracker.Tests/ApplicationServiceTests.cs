using System.ComponentModel.DataAnnotations;
using JobTracker.Application.Applications;
using JobTracker.Data;
using JobTracker.Data.Domain;
using JobTracker.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JobTracker.Tests;

[Collection(MariaDbCollection.Name)]
public sealed class ApplicationServiceTests(MariaDbFixture db) : IAsyncLifetime
{
    private TenantHarness _h = null!;
    private string _user = "";

    public async Task InitializeAsync()
    {
        _h = new TenantHarness(db.ConnectionString);
        _user = await _h.CreateUserAsync();
    }

    public async Task DisposeAsync() => await _h.DisposeAsync();

    private Task<T> Run<T>(Func<JobApplicationService, Task<T>> action) =>
        _h.AsAsync(_user, sp => action(sp.GetRequiredService<JobApplicationService>()));

    [Fact]
    public async Task An_application_round_trips_every_field()
    {
        var input = new JobApplicationInput
        {
            Company = "  Acme Corp ",
            JobTitle = "Staff Engineer",
            PostingUrl = "https://jobs.example.com/123",
            Source = "Referral",
            Location = "Remote (US)",
            EmploymentType = EmploymentType.PartTime,
            WorkArrangement = WorkArrangement.Hybrid,
            PayMin = 95000.50m,
            PayMax = 120000m,
            PayPeriod = PayPeriod.Yearly,
            PayCurrency = "usd",
            Status = ApplicationStatus.Interviewing,
            DateApplied = new DateOnly(2026, 2, 3),
            FollowUpDate = new DateOnly(2026, 2, 20),
            Notes = "Met the team.\nSecond line.",
        };

        var created = await Run(s => s.CreateAsync(input));
        var loaded = (await Run(s => s.GetAsync(created.Id)))!;

        Assert.Equal("Acme Corp", loaded.Company);
        Assert.Equal("https://jobs.example.com/123", loaded.PostingUrl);
        Assert.Equal("Referral", loaded.Source);
        Assert.Equal("Remote (US)", loaded.Location);
        Assert.Equal(EmploymentType.PartTime, loaded.EmploymentType);
        Assert.Equal(WorkArrangement.Hybrid, loaded.WorkArrangement);
        Assert.Equal(95000.50m, loaded.PayMin);
        Assert.Equal(120000m, loaded.PayMax);
        Assert.Equal(PayPeriod.Yearly, loaded.PayPeriod);
        Assert.Equal("USD", loaded.PayCurrency);
        Assert.Equal(ApplicationStatus.Interviewing, loaded.Status);
        Assert.Equal(new DateOnly(2026, 2, 3), loaded.DateApplied);
        Assert.Equal(new DateOnly(2026, 2, 20), loaded.FollowUpDate);
        Assert.Equal("Met the team.\nSecond line.", loaded.Notes);
        Assert.Equal(TimeSpan.Zero, loaded.CreatedAt.Offset);
    }

    [Fact]
    public async Task Enums_are_stored_by_name()
    {
        var created = await Run(s => s.CreateAsync(TenantHarness.SampleApplication()));
        var stored = await _h.AsAsync(null, async sp =>
        {
            var context = sp.GetRequiredService<ApplicationDbContext>();
            await using var command = context.Database.GetDbConnection().CreateCommand();
            await context.Database.OpenConnectionAsync();
            command.CommandText = $"SELECT Status, EmploymentType, WorkArrangement FROM JobApplications WHERE Id = '{created.Id}'";
            await using var reader = await command.ExecuteReaderAsync();
            await reader.ReadAsync();
            return $"{reader.GetString(0)}/{reader.GetString(1)}/{reader.GetString(2)}";
        });
        Assert.Equal("Applied/FullTime/OnSite", stored);
    }

    [Fact]
    public async Task Status_changes_are_timestamped_and_applied_fills_the_date()
    {
        var created = await Run(s => s.CreateAsync(new JobApplicationInput { Company = "C", JobTitle = "T" }));
        Assert.Equal(ApplicationStatus.Saved, created.Status);
        Assert.Null(created.DateApplied);

        Assert.True(await Run(s => s.ChangeStatusAsync(created.Id, ApplicationStatus.Applied)));
        var loaded = (await Run(s => s.GetAsync(created.Id)))!;
        Assert.Equal(ApplicationStatus.Applied, loaded.Status);
        Assert.Equal(DateOnly.FromDateTime(DateTime.UtcNow), loaded.DateApplied);
        Assert.True(loaded.StatusChangedAt >= created.StatusChangedAt - TimeSpan.FromMilliseconds(1), $"the status timestamp moved backwards: created={created.StatusChangedAt:O} loaded={loaded.StatusChangedAt:O} now={DateTimeOffset.UtcNow:O}");
    }

    [Fact]
    public async Task Update_changes_a_row_and_a_missing_id_is_reported()
    {
        var created = await Run(s => s.CreateAsync(TenantHarness.SampleApplication()));
        Assert.True(await Run(s => s.UpdateAsync(created.Id, TenantHarness.SampleApplication("New Co", "New Title"))));
        Assert.Equal("New Co", (await Run(s => s.GetAsync(created.Id)))!.Company);
        Assert.False(await Run(s => s.UpdateAsync(Guid.NewGuid(), TenantHarness.SampleApplication())));
        Assert.False(await Run(s => s.DeleteAsync(Guid.NewGuid())));
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:text/html,<script>alert(1)</script>")]
    [InlineData("ftp://example.com/x")]
    [InlineData("not a url")]
    public async Task Unsafe_posting_urls_are_rejected(string url)
    {
        var input = TenantHarness.SampleApplication();
        input.PostingUrl = url;
        await Assert.ThrowsAsync<ValidationException>(() => Run(s => s.CreateAsync(input)));
    }

    [Fact]
    public async Task Invalid_input_is_rejected_by_the_service_not_only_the_page()
    {
        var empty = new JobApplicationInput();
        await Assert.ThrowsAsync<ValidationException>(() => Run(s => s.CreateAsync(empty)));

        var longName = TenantHarness.SampleApplication(new string('x', 201));
        await Assert.ThrowsAsync<ValidationException>(() => Run(s => s.CreateAsync(longName)));

        var badPay = TenantHarness.SampleApplication();
        badPay.PayMin = 200;
        badPay.PayMax = 100;
        await Assert.ThrowsAsync<ValidationException>(() => Run(s => s.CreateAsync(badPay)));

        var badCurrency = TenantHarness.SampleApplication();
        badCurrency.PayMin = 1;
        badCurrency.PayCurrency = "DOLLARS";
        await Assert.ThrowsAsync<ValidationException>(() => Run(s => s.CreateAsync(badCurrency)));

        var badEnum = TenantHarness.SampleApplication();
        badEnum.Status = (ApplicationStatus)999;
        await Assert.ThrowsAsync<ValidationException>(() => Run(s => s.CreateAsync(badEnum)));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Run(s => s.ChangeStatusAsync(Guid.NewGuid(), (ApplicationStatus)999)));

        Assert.Equal((0, 0, 0), await _h.CountAllAsync(_user));
    }

    [Fact]
    public async Task Contacts_and_interactions_validate_and_order_correctly()
    {
        var app = await Run(s => s.CreateAsync(TenantHarness.SampleApplication()));
        await _h.AsAsync(_user, async sp =>
        {
            var contacts = sp.GetRequiredService<ContactService>();
            await Assert.ThrowsAsync<ValidationException>(() => contacts.AddAsync(app.Id, new ContactInput { Name = "X", Email = "not-an-email" }));
            await Assert.ThrowsAsync<ValidationException>(() => contacts.AddAsync(app.Id, new ContactInput { Name = "X", LinkedInUrl = "javascript:alert(1)" }));
            await contacts.AddAsync(app.Id, new ContactInput { Name = "Zed" });
            await contacts.AddAsync(app.Id, new ContactInput { Name = "Amy", LinkedInUrl = "https://www.linkedin.com/in/amy" });

            var interactions = sp.GetRequiredService<InteractionService>();
            await interactions.AddAsync(app.Id, new InteractionInput { OccurredAt = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero), Summary = "First" });
            await interactions.AddAsync(app.Id, new InteractionInput { OccurredAt = new DateTimeOffset(2026, 1, 5, 9, 0, 0, TimeSpan.FromHours(-5)), Type = InteractionType.Interview, Summary = "Second" });
            await Assert.ThrowsAsync<ValidationException>(() => interactions.AddAsync(app.Id, new InteractionInput { Summary = "" }));
        });

        var loaded = (await Run(s => s.GetAsync(app.Id)))!;
        Assert.Equal(["Amy", "Zed"], loaded.Contacts.Select(c => c.Name).ToArray());
        Assert.Equal(["Second", "First"], loaded.Interactions.Select(i => i.Summary).ToArray());
        Assert.Equal(TimeSpan.Zero, loaded.Interactions[0].OccurredAt.Offset);
        Assert.Equal(new DateTimeOffset(2026, 1, 5, 14, 0, 0, TimeSpan.Zero), loaded.Interactions[0].OccurredAt);
    }

    [Fact]
    public async Task Listing_filters_sorts_and_pages()
    {
        for (var i = 1; i <= 25; i++)
        {
            var input = TenantHarness.SampleApplication($"Company {i:00}", i % 2 == 0 ? "Data Engineer" : "Web Developer");
            input.Status = i % 5 == 0 ? ApplicationStatus.Offer : ApplicationStatus.Applied;
            input.EmploymentType = i % 3 == 0 ? EmploymentType.PartTime : EmploymentType.FullTime;
            input.WorkArrangement = i % 4 == 0 ? WorkArrangement.Remote : WorkArrangement.OnSite;
            input.Location = i == 7 ? "Reykjavik" : "Austin";
            await Run(s => s.CreateAsync(input));
        }

        var first = await Run(s => s.ListAsync(new JobApplicationQuery { Sort = ApplicationSort.Company, Descending = false }));
        Assert.Equal(25, first.Total);
        Assert.Equal(20, first.Items.Count);
        Assert.Equal(2, first.TotalPages);
        Assert.Equal("Company 01", first.Items[0].Company);

        var second = await Run(s => s.ListAsync(new JobApplicationQuery { Sort = ApplicationSort.Company, Descending = false, Page = 2 }));
        Assert.Equal(5, second.Items.Count);
        Assert.Equal("Company 25", second.Items[^1].Company);

        Assert.Equal(5, (await Run(s => s.ListAsync(new JobApplicationQuery { Status = ApplicationStatus.Offer }))).Total);
        Assert.Equal(8, (await Run(s => s.ListAsync(new JobApplicationQuery { EmploymentType = EmploymentType.PartTime }))).Total);
        Assert.Equal(6, (await Run(s => s.ListAsync(new JobApplicationQuery { WorkArrangement = WorkArrangement.Remote }))).Total);
        Assert.Equal(12, (await Run(s => s.ListAsync(new JobApplicationQuery { Search = "data" }))).Total);
        Assert.Equal(1, (await Run(s => s.ListAsync(new JobApplicationQuery { Search = "reykjavik" }))).Total);
        Assert.Equal(1, (await Run(s => s.ListAsync(new JobApplicationQuery { Search = "company 07 reykja" }))).Total);
        Assert.Equal(0, (await Run(s => s.ListAsync(new JobApplicationQuery { Search = "nothing matches this" }))).Total);

        // Page size and page number are clamped, never trusted.
        var clamped = await Run(s => s.ListAsync(new JobApplicationQuery { PageSize = 100000, Page = -5 }));
        Assert.Equal(25, clamped.Items.Count);
        Assert.Equal(1, clamped.Page);
        Assert.Equal(JobApplicationQuery.MaxPageSize, clamped.PageSize);
    }

    [Fact]
    public async Task Sorting_by_status_follows_the_workflow_and_undated_rows_sort_last()
    {
        foreach (var (company, status, date) in new (string, ApplicationStatus, DateOnly?)[]
        {
            ("A-Offer", ApplicationStatus.Offer, new DateOnly(2026, 3, 3)),
            ("B-Saved", ApplicationStatus.Saved, null),
            ("C-Ghosted", ApplicationStatus.Ghosted, new DateOnly(2026, 1, 1)),
            ("D-Applied", ApplicationStatus.Applied, new DateOnly(2026, 2, 2)),
            ("E-Interviewing", ApplicationStatus.Interviewing, null),
        })
        {
            var input = TenantHarness.SampleApplication(company, "Role");
            input.Status = status;
            input.DateApplied = date;
            var created = await Run(s => s.CreateAsync(input));
            Assert.Equal(created.Id, created.Id);
        }

        var byStatus = await Run(s => s.ListAsync(new JobApplicationQuery { Sort = ApplicationSort.Status, Descending = false }));
        Assert.Equal(["B-Saved", "D-Applied", "E-Interviewing", "A-Offer", "C-Ghosted"], byStatus.Items.Select(a => a.Company).ToArray());

        var oldestFirst = await Run(s => s.ListAsync(new JobApplicationQuery { Sort = ApplicationSort.DateApplied, Descending = false }));
        Assert.Equal(["C-Ghosted", "D-Applied", "A-Offer"], oldestFirst.Items.Take(3).Select(a => a.Company).ToArray());
        var newestFirst = await Run(s => s.ListAsync(new JobApplicationQuery { Sort = ApplicationSort.DateApplied, Descending = true }));
        Assert.Equal(["A-Offer", "D-Applied", "C-Ghosted"], newestFirst.Items.Take(3).Select(a => a.Company).ToArray());
        Assert.All(newestFirst.Items.Skip(3), a => Assert.Null(a.DateApplied));
    }

    [Fact]
    public async Task Marking_applied_fills_the_date_the_same_way_from_every_path()
    {
        var viaCreate = await Run(s => s.CreateAsync(new JobApplicationInput { Company = "C", JobTitle = "T", Status = ApplicationStatus.Applied }));
        Assert.NotNull(viaCreate.DateApplied);

        var saved = await Run(s => s.CreateAsync(new JobApplicationInput { Company = "C2", JobTitle = "T" }));
        Assert.True(await Run(s => s.UpdateAsync(saved.Id, new JobApplicationInput { Company = "C2", JobTitle = "T", Status = ApplicationStatus.Applied })));
        Assert.NotNull((await Run(s => s.GetAsync(saved.Id)))!.DateApplied);

        // An explicit date is never overwritten.
        var explicitDate = await Run(s => s.CreateAsync(new JobApplicationInput { Company = "C3", JobTitle = "T", Status = ApplicationStatus.Applied, DateApplied = new DateOnly(2026, 1, 2) }));
        Assert.Equal(new DateOnly(2026, 1, 2), explicitDate.DateApplied);
    }

    [Fact]
    public async Task A_blank_currency_defaults_to_usd_when_pay_is_given()
    {
        var created = await Run(s => s.CreateAsync(new JobApplicationInput { Company = "C", JobTitle = "T", PayMin = 10, PayCurrency = "" }));
        Assert.Equal("USD", created.PayCurrency);
    }

    [Fact]
    public async Task Search_treats_wildcards_and_quotes_as_plain_text()
    {
        await Run(s => s.CreateAsync(TenantHarness.SampleApplication("100% Remote Inc", "Dev")));
        await Run(s => s.CreateAsync(TenantHarness.SampleApplication("O'Brien & Sons", "Dev")));
        await Run(s => s.CreateAsync(TenantHarness.SampleApplication("Plain Co", "Dev")));

        Assert.Equal(1, (await Run(s => s.ListAsync(new JobApplicationQuery { Search = "%" }))).Total);
        Assert.Equal(0, (await Run(s => s.ListAsync(new JobApplicationQuery { Search = "_" }))).Total);
        Assert.Equal(1, (await Run(s => s.ListAsync(new JobApplicationQuery { Search = "O'Brien" }))).Total);
        Assert.Equal(0, (await Run(s => s.ListAsync(new JobApplicationQuery { Search = "' OR 1=1 --" }))).Total);
        Assert.Equal(0, (await Run(s => s.ListAsync(new JobApplicationQuery { Search = "x'; DROP TABLE JobApplications; --" }))).Total);
        Assert.Equal(3, (await Run(s => s.ListAsync(new JobApplicationQuery()))).Total);
    }
}
