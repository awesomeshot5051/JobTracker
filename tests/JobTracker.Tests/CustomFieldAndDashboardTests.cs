using System.ComponentModel.DataAnnotations;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using JobTracker.Application.Applications;
using JobTracker.Application.Dashboard;
using JobTracker.Application.DataExport;
using JobTracker.Application.CustomFields;
using JobTracker.Data;
using JobTracker.Data.Domain;
using JobTracker.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using JobTracker.Data.Identity;

namespace JobTracker.Tests;

[Collection(MariaDbCollection.Name)]
public sealed class CustomFieldAndDashboardTests(MariaDbFixture db) : IAsyncLifetime
{
    private TenantHarness _h = null!;
    private string _a = "";
    private string _b = "";

    public async Task InitializeAsync()
    {
        _h = new TenantHarness(db.ConnectionString);
        _a = await _h.CreateUserAsync();
        _b = await _h.CreateUserAsync();
    }

    public async Task DisposeAsync() => await _h.DisposeAsync();

    private Task<T> AsA<T>(Func<IServiceProvider, Task<T>> action) => _h.AsAsync(_a, action);

    private Task<T> AsB<T>(Func<IServiceProvider, Task<T>> action) => _h.AsAsync(_b, action);

    private static CustomFieldInput Field(string name, CustomFieldType type = CustomFieldType.Text, string? options = null) =>
        new() { Name = name, Type = type, Options = options };

    [Fact]
    public async Task Custom_fields_are_per_user_in_shared_tables()
    {
        var aSalary = await AsA(sp => sp.GetRequiredService<CustomFieldService>().CreateAsync(Field("Salary band")));
        var bSalary = await AsB(sp => sp.GetRequiredService<CustomFieldService>().CreateAsync(Field("Salary band")));
        Assert.NotEqual(aSalary.Id, bSalary.Id);

        Assert.Equal([aSalary.Id], (await AsA(sp => sp.GetRequiredService<CustomFieldService>().ListAsync())).Select(d => d.Id).ToArray());
        Assert.Equal([bSalary.Id], (await AsB(sp => sp.GetRequiredService<CustomFieldService>().ListAsync())).Select(d => d.Id).ToArray());
    }

    [Fact]
    public async Task One_user_cannot_see_edit_or_delete_anothers_custom_fields()
    {
        var mine = await AsA(sp => sp.GetRequiredService<CustomFieldService>().CreateAsync(Field("Private field")));

        Assert.Null(await AsB(sp => sp.GetRequiredService<CustomFieldService>().GetAsync(mine.Id)));
        Assert.False(await AsB(sp => sp.GetRequiredService<CustomFieldService>().UpdateAsync(mine.Id, Field("Hijacked"))));
        Assert.False(await AsB(sp => sp.GetRequiredService<CustomFieldService>().DeleteAsync(mine.Id)));
        Assert.Equal("Private field", (await AsA(sp => sp.GetRequiredService<CustomFieldService>().GetAsync(mine.Id)))!.Name);
    }

    [Fact]
    public async Task A_value_for_another_users_field_is_rejected_and_never_stored()
    {
        var aField = await AsA(sp => sp.GetRequiredService<CustomFieldService>().CreateAsync(Field("A only")));
        var input = TenantHarness.SampleApplication();
        input.CustomFields[aField.Id] = "smuggled";

        await Assert.ThrowsAsync<ValidationException>(() => AsB(sp => sp.GetRequiredService<JobApplicationService>().CreateAsync(input)));
        Assert.Equal((0, 0, 0), await _h.CountAllAsync(_b));

        // A value for a made-up id fails the same way.
        var fake = TenantHarness.SampleApplication();
        fake.CustomFields[Guid.NewGuid()] = "x";
        await Assert.ThrowsAsync<ValidationException>(() => AsA(sp => sp.GetRequiredService<JobApplicationService>().CreateAsync(fake)));
    }

    [Fact]
    public async Task Names_are_unique_per_user_ignoring_case_and_cannot_clash_with_built_in_columns()
    {
        await AsA(sp => sp.GetRequiredService<CustomFieldService>().CreateAsync(Field("Hiring manager")));
        await Assert.ThrowsAsync<ValidationException>(() => AsA(sp => sp.GetRequiredService<CustomFieldService>().CreateAsync(Field("hiring MANAGER"))));
        await Assert.ThrowsAsync<ValidationException>(() => AsA(sp => sp.GetRequiredService<CustomFieldService>().CreateAsync(Field("Company"))));
        await Assert.ThrowsAsync<ValidationException>(() => AsA(sp => sp.GetRequiredService<CustomFieldService>().CreateAsync(Field(""))));
        await Assert.ThrowsAsync<ValidationException>(() => AsA(sp => sp.GetRequiredService<CustomFieldService>().CreateAsync(Field("Choice", CustomFieldType.Select, "only one"))));
    }

    [Fact]
    public async Task There_is_a_limit_on_how_many_fields_one_user_can_have()
    {
        for (var i = 0; i < CustomFieldService.MaxFieldsPerUser; i++)
        {
            await AsA(sp => sp.GetRequiredService<CustomFieldService>().CreateAsync(Field($"Field {i}")));
        }

        await Assert.ThrowsAsync<ValidationException>(() => AsA(sp => sp.GetRequiredService<CustomFieldService>().CreateAsync(Field("One too many"))));
        // The other user is unaffected.
        await AsB(sp => sp.GetRequiredService<CustomFieldService>().CreateAsync(Field("Fine")));
    }

    [Fact]
    public async Task Values_are_validated_by_type_stored_and_read_back()
    {
        var fields = new Dictionary<string, CustomFieldDefinition>();
        foreach (var (name, type, options) in new (string, CustomFieldType, string?)[]
        {
            ("Notes text", CustomFieldType.Text, null),
            ("Openings", CustomFieldType.Number, null),
            ("Deadline", CustomFieldType.Date, null),
            ("Sponsors visa", CustomFieldType.Checkbox, null),
            ("Stage", CustomFieldType.Select, "Round one\nRound two\nFinal"),
        })
        {
            fields[name] = await AsA(sp => sp.GetRequiredService<CustomFieldService>().CreateAsync(Field(name, type, options)));
        }

        var input = TenantHarness.SampleApplication();
        input.CustomFields[fields["Notes text"].Id] = "  some text ";
        input.CustomFields[fields["Openings"].Id] = "1,234.50";
        input.CustomFields[fields["Deadline"].Id] = "2026-05-01";
        input.CustomFields[fields["Sponsors visa"].Id] = "TRUE";
        input.CustomFields[fields["Stage"].Id] = "final";
        var created = await AsA(sp => sp.GetRequiredService<JobApplicationService>().CreateAsync(input));

        var values = CustomFieldValues.Parse(created.CustomFieldsJson);
        Assert.Equal("some text", values[fields["Notes text"].Id]);
        Assert.Equal("1234.50", values[fields["Openings"].Id]);
        Assert.Equal("2026-05-01", values[fields["Deadline"].Id]);
        Assert.Equal("true", values[fields["Sponsors visa"].Id]);
        Assert.Equal("Final", values[fields["Stage"].Id]);

        foreach (var (field, bad) in new[]
        {
            ("Openings", "many"), ("Deadline", "soon"), ("Sponsors visa", "maybe"), ("Stage", "Round nine"), ("Notes text", new string('x', 501)),
        })
        {
            var invalid = TenantHarness.SampleApplication();
            invalid.CustomFields[fields[field].Id] = bad;
            await Assert.ThrowsAsync<ValidationException>(() => AsA(sp => sp.GetRequiredService<JobApplicationService>().CreateAsync(invalid)));
        }

        // Blank values clear a field.
        var edit = JobApplicationInput.From((await AsA(sp => sp.GetRequiredService<JobApplicationService>().GetAsync(created.Id)))!);
        edit.CustomFields[fields["Openings"].Id] = "";
        Assert.True(await AsA(sp => sp.GetRequiredService<JobApplicationService>().UpdateAsync(created.Id, edit)));
        var after = CustomFieldValues.Parse((await AsA(sp => sp.GetRequiredService<JobApplicationService>().GetAsync(created.Id)))!.CustomFieldsJson);
        Assert.False(after.ContainsKey(fields["Openings"].Id));
        Assert.Equal("some text", after[fields["Notes text"].Id]);
    }

    [Fact]
    public async Task Deleting_a_field_removes_its_values_but_not_the_other_fields_or_other_users_data()
    {
        var keep = await AsA(sp => sp.GetRequiredService<CustomFieldService>().CreateAsync(Field("Keep")));
        var drop = await AsA(sp => sp.GetRequiredService<CustomFieldService>().CreateAsync(Field("Drop")));
        var input = TenantHarness.SampleApplication();
        input.CustomFields[keep.Id] = "kept";
        input.CustomFields[drop.Id] = "dropped";
        var created = await AsA(sp => sp.GetRequiredService<JobApplicationService>().CreateAsync(input));

        var bField = await AsB(sp => sp.GetRequiredService<CustomFieldService>().CreateAsync(Field("Drop")));
        var bInput = TenantHarness.SampleApplication("B Co", "B");
        bInput.CustomFields[bField.Id] = "b value";
        var bApp = await AsB(sp => sp.GetRequiredService<JobApplicationService>().CreateAsync(bInput));

        Assert.True(await AsA(sp => sp.GetRequiredService<CustomFieldService>().DeleteAsync(drop.Id)));

        var values = CustomFieldValues.Parse((await AsA(sp => sp.GetRequiredService<JobApplicationService>().GetAsync(created.Id)))!.CustomFieldsJson);
        Assert.Equal(["kept"], values.Values.ToArray());
        var bValues = CustomFieldValues.Parse((await AsB(sp => sp.GetRequiredService<JobApplicationService>().GetAsync(bApp.Id)))!.CustomFieldsJson);
        Assert.Equal(["b value"], bValues.Values.ToArray());
    }

    [Fact]
    public async Task The_dashboard_counts_follow_ups_and_recent_activity_for_the_current_user_only()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        async Task<Guid> Add(string company, ApplicationStatus status, DateOnly? followUp)
        {
            var input = TenantHarness.SampleApplication(company, "Role");
            input.Status = status;
            input.FollowUpDate = followUp;
            return (await AsA(sp => sp.GetRequiredService<JobApplicationService>().CreateAsync(input))).Id;
        }

        await Add("Overdue", ApplicationStatus.Applied, today.AddDays(-3));
        await Add("DueToday", ApplicationStatus.Screening, today);
        await Add("Soon", ApplicationStatus.Interviewing, today.AddDays(5));
        await Add("Later", ApplicationStatus.Applied, today.AddDays(30));
        await Add("Closed but dated", ApplicationStatus.Rejected, today.AddDays(-9));
        await Add("Ghosted dated", ApplicationStatus.Ghosted, today.AddDays(-9));
        var withTimeline = await Add("Has timeline", ApplicationStatus.Offer, null);
        await AsA(sp => sp.GetRequiredService<InteractionService>().AddAsync(withTimeline, new InteractionInput { Type = InteractionType.Call, Summary = "Offer call" }));

        // User B has loud data that must never leak in.
        var bInput = TenantHarness.SampleApplication("B Overdue", "Role");
        bInput.FollowUpDate = today.AddDays(-30);
        var bApp = await AsB(sp => sp.GetRequiredService<JobApplicationService>().CreateAsync(bInput));
        await AsB(sp => sp.GetRequiredService<InteractionService>().AddAsync(bApp.Id, new InteractionInput { Summary = "B secret" }));

        var data = await AsA(sp => sp.GetRequiredService<DashboardService>().GetAsync());

        Assert.Equal(7, data.Total);
        Assert.Equal(5, data.Active);
        Assert.Equal(9, data.StatusCounts.Count);
        Assert.Equal(2, data.StatusCounts.Single(kv => kv.Key == ApplicationStatus.Applied).Value);
        Assert.Equal(0, data.StatusCounts.Single(kv => kv.Key == ApplicationStatus.Accepted).Value);
        Assert.Equal(["Overdue", "DueToday"], data.FollowUpsDue.Select(a => a.Company).ToArray());
        Assert.Equal(["Soon"], data.FollowUpsSoon.Select(a => a.Company).ToArray());
        Assert.Equal(["Offer call"], data.RecentInteractions.Select(i => i.Summary).ToArray());
        Assert.Equal("Has timeline", data.RecentInteractions[0].Company);
        Assert.DoesNotContain(data.RecentApplications, a => a.Company.StartsWith("B ", StringComparison.Ordinal));

        var bData = await AsB(sp => sp.GetRequiredService<DashboardService>().GetAsync());
        Assert.Equal(1, bData.Total);
        Assert.Equal(["B Overdue"], bData.FollowUpsDue.Select(a => a.Company).ToArray());
        Assert.Equal(["B secret"], bData.RecentInteractions.Select(i => i.Summary).ToArray());
    }

    [Fact]
    public async Task An_empty_dashboard_is_all_zeros()
    {
        var data = await AsA(sp => sp.GetRequiredService<DashboardService>().GetAsync());
        Assert.Equal(0, data.Total);
        Assert.All(data.StatusCounts, kv => Assert.Equal(0, kv.Value));
        Assert.Empty(data.FollowUpsDue);
    }

    [Fact]
    public async Task Import_is_all_or_nothing()
    {
        var good = TenantHarness.SampleApplication("Good", "Role");
        var bad = TenantHarness.SampleApplication("Bad", "Role");
        bad.PostingUrl = "javascript:alert(1)";

        await Assert.ThrowsAsync<ValidationException>(() => AsA(sp => sp.GetRequiredService<JobApplicationService>().ImportAsync([good, bad])));
        Assert.Equal((0, 0, 0), await _h.CountAllAsync(_a));

        Assert.Equal(2, await AsA(sp => sp.GetRequiredService<JobApplicationService>().ImportAsync([good, TenantHarness.SampleApplication("Second", "Role")])));
        Assert.Equal((2, 0, 0), await _h.CountAllAsync(_a));
        Assert.Equal((0, 0, 0), await _h.CountAllAsync(_b));
    }

    [Fact]
    public async Task The_data_export_contains_everything_for_the_user_and_nothing_secret_or_foreign()
    {
        var field = await AsA(sp => sp.GetRequiredService<CustomFieldService>().CreateAsync(Field("Stage", CustomFieldType.Select, "One\nTwo")));
        var input = TenantHarness.SampleApplication("Export Co", "Exporter");
        input.CustomFields[field.Id] = "Two";
        var app = await AsA(sp => sp.GetRequiredService<JobApplicationService>().CreateAsync(input));
        await AsA(sp => sp.GetRequiredService<ContactService>().AddAsync(app.Id, new ContactInput { Name = "Casey Contact", Email = "casey@x.test" }));
        await AsA(sp => sp.GetRequiredService<InteractionService>().AddAsync(app.Id, new InteractionInput { Type = InteractionType.Email, Summary = "Sent résumé" }));
        await AsB(sp => sp.GetRequiredService<JobApplicationService>().CreateAsync(TenantHarness.SampleApplication("Other Person Co", "Hidden")));

        // Give A a password hash and an authenticator key so the test can prove they are not exported.
        string secretHash = "";
        await _h.AsAsync(null, async sp =>
        {
            var users = sp.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByIdAsync(_a))!;
            Assert.True((await users.AddPasswordAsync(user, "Correct-Horse-Battery-9")).Succeeded);
            await users.ResetAuthenticatorKeyAsync(user);
            secretHash = (await users.FindByIdAsync(_a))!.PasswordHash!;
        });

        var zip = await AsA(sp => sp.GetRequiredService<DataExportService>().BuildZipAsync());
        using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        string Read(string name)
        {
            using var reader = new StreamReader(archive.GetEntry(name)!.Open(), Encoding.UTF8);
            return reader.ReadToEnd();
        }

        Assert.Equal(["account.json", "applications.csv", "contacts.csv", "interactions.csv"], archive.Entries.Select(e => e.FullName).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Contains("Export Co", Read("applications.csv"), StringComparison.Ordinal);
        Assert.Contains("Two", Read("applications.csv"), StringComparison.Ordinal);
        Assert.Contains("Casey Contact", Read("contacts.csv"), StringComparison.Ordinal);
        Assert.Contains("Export Co / Exporter", Read("contacts.csv"), StringComparison.Ordinal);
        Assert.Contains("Sent résumé", Read("interactions.csv"), StringComparison.Ordinal);

        var accountJson = Read("account.json");
        using var json = JsonDocument.Parse(accountJson);
        Assert.Equal(1, json.RootElement.GetProperty("counts").GetProperty("applications").GetInt32());
        Assert.True(json.RootElement.GetProperty("account").GetProperty("hasPassword").GetBoolean());

        var everything = string.Join('\n', archive.Entries.Select(e => Read(e.FullName)));
        Assert.DoesNotContain("Other Person Co", everything, StringComparison.Ordinal);
        Assert.DoesNotContain(secretHash, everything, StringComparison.Ordinal);
        Assert.DoesNotContain("SecurityStamp", everything, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PasswordHash", everything, StringComparison.OrdinalIgnoreCase);

        // The applications file can be imported again.
        var again = ApplicationCsv.Parse(Read("applications.csv").TrimStart('\uFEFF'), [field]);
        Assert.Empty(again.Errors);
        Assert.Equal("Two", again.Rows[0].Input.CustomFields[field.Id]);
    }
}
