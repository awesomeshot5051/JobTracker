using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using JobTracker.Data;
using JobTracker.Data.Identity;
using JobTracker.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JobTracker.Tests;

[Collection(MariaDbCollection.Name)]
public sealed partial class Phase5WebTests(MariaDbFixture db) : IAsyncLifetime
{
    private AppFactory _factory = null!;

    public Task InitializeAsync()
    {
        _factory = new AppFactory(db.ConnectionString);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private static string PathOf(HttpResponseMessage response)
    {
        var location = response.Headers.Location!;
        return location.IsAbsoluteUri ? location.AbsolutePath : location.OriginalString.Split('?')[0];
    }

    private static Dictionary<string, string> AppFields(string company, string title = "Engineer", string status = "Applied", string? followUp = null)
    {
        var fields = new Dictionary<string, string>
        {
            ["Input.Company"] = company,
            ["Input.JobTitle"] = title,
            ["Input.Status"] = status,
            ["Input.EmploymentType"] = "FullTime",
            ["Input.WorkArrangement"] = "Remote",
        };
        if (followUp is not null)
        {
            fields["Input.FollowUpDate"] = followUp;
        }

        return fields;
    }

    private static async Task AddApplicationAsync(HttpClient client, Dictionary<string, string> fields)
    {
        var response = await FormHelper.PostFormAsync(client, "/Applications/Create", fields);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    }

    private static async Task<HttpResponseMessage> UploadAsync(HttpClient client, string pagePath, string postPath, byte[] content, string fileName = "jobs.csv")
    {
        var token = await FormHelper.GetTokenAsync(client, pagePath);
        using var form = new MultipartFormDataContent { { new StringContent(token), "__RequestVerificationToken" } };
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/csv");
        form.Add(file, "file", fileName);
        return await client.PostAsync(postPath, form);
    }

    [Fact]
    public async Task The_landing_page_never_shows_tenant_data_and_sends_full_sessions_to_the_dashboard()
    {
        using var anonymous = _factory.CreateBrowser();
        var landing = await anonymous.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, landing.StatusCode);
        Assert.Contains("Create account", await landing.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var dashboard = await anonymous.GetAsync("/Dashboard");
        Assert.Equal("/Account/Login", PathOf(dashboard));

        var user = await TestUsers.CreateAsync(_factory);
        var home = await user.Client.GetAsync("/");
        Assert.Equal(HttpStatusCode.Redirect, home.StatusCode);
        Assert.Equal("/Dashboard", PathOf(home));
    }

    [Fact]
    public async Task A_password_only_session_cannot_open_the_dashboard_or_the_data_pages()
    {
        var email = $"user-{Guid.NewGuid():N}@example.test";
        using var client = _factory.CreateBrowser();
        await FormHelper.PostFormAsync(client, "/Account/Register", new Dictionary<string, string> { ["Input.Email"] = email, ["Input.Password"] = TestUsers.Password, ["Input.ConfirmPassword"] = TestUsers.Password });
        await client.GetAsync(FormHelper.ExtractLink(_factory.Mail.Last(email).TextBody, "/Account/ConfirmEmail"));
        await FormHelper.PostFormAsync(client, "/Account/Login", new Dictionary<string, string> { ["Input.Email"] = email, ["Input.Password"] = TestUsers.Password });

        foreach (var path in new[] { "/Dashboard", "/Applications/Import", "/Applications?handler=Export", "/Settings/CustomFields", "/Account/Manage/Data", "/Account/Manage/Data?handler=Download", "/Account/Manage/DeleteAccount" })
        {
            var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal("/Account/Manage/SecondFactor", PathOf(response));
        }

        var landing = await client.GetStringAsync("/");
        Assert.Contains("second step", landing, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_dashboard_shows_counts_and_follow_ups_for_the_signed_in_user_only()
    {
        var user = await TestUsers.CreateAsync(_factory);
        var other = await TestUsers.CreateAsync(_factory);
        var yesterday = DateTime.UtcNow.AddDays(-1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        await AddApplicationAsync(user.Client, AppFields("Overdue Co", followUp: yesterday));
        await AddApplicationAsync(user.Client, AppFields("Offer Co", status: "Offer"));
        await AddApplicationAsync(other.Client, AppFields("Hidden Co", followUp: yesterday));

        var html = await user.Client.GetStringAsync("/Dashboard");

        Assert.Contains("2 tracked", html, StringComparison.Ordinal);
        Assert.Contains("Overdue Co", html, StringComparison.Ordinal);
        Assert.Contains("Due " + yesterday, html, StringComparison.Ordinal);
        Assert.Contains("href=\"/Applications?status=Offer\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Hidden Co", html, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"<script(?![^>]*\bsrc=)", html);
    }

    [Fact]
    public async Task Exporting_downloads_only_my_applications_as_a_csv_file()
    {
        var user = await TestUsers.CreateAsync(_factory);
        var other = await TestUsers.CreateAsync(_factory);
        await AddApplicationAsync(user.Client, AppFields("=Evil(1)", "Dev, Senior"));
        await AddApplicationAsync(other.Client, AppFields("Not Mine Co"));

        var response = await user.Client.GetAsync("/Applications?handler=Export");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/csv", response.Content.Headers.ContentType!.MediaType);
        Assert.Contains("attachment", response.Content.Headers.ContentDisposition!.DispositionType, StringComparison.Ordinal);
        Assert.EndsWith(".csv", response.Content.Headers.ContentDisposition.FileName!.Trim('"'), StringComparison.Ordinal);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        var text = Encoding.UTF8.GetString(bytes);
        Assert.Contains("'=Evil(1)", text, StringComparison.Ordinal);
        Assert.Contains("\"Dev, Senior\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Not Mine Co", text, StringComparison.Ordinal);
        Assert.Equal("no-store", response.Headers.GetValues("Cache-Control").Single());
    }

    [Fact]
    public async Task Importing_a_valid_file_adds_the_applications()
    {
        var user = await TestUsers.CreateAsync(_factory);
        const string csv = "Company,Job title,Status,Date applied,Notes\r\nImported One,Dev,Applied,2026-03-14,\"line1\nline2\"\r\n'=Looks like a formula,Ops,Saved,,\r\n";

        var response = await UploadAsync(user.Client, "/Applications/Import", "/Applications/Import", Encoding.UTF8.GetBytes(csv));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var list = await user.Client.GetStringAsync("/Applications");
        Assert.Contains("Imported One", list, StringComparison.Ordinal);
        Assert.Contains("Imported 2 applications.", list, StringComparison.Ordinal);
        // The protective apostrophe is removed on the way in, so the text is stored as typed.
        Assert.Contains("=Looks like a formula", list, StringComparison.Ordinal);
        Assert.DoesNotContain("'=Looks", list, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_file_with_any_bad_row_imports_nothing_and_says_why()
    {
        var user = await TestUsers.CreateAsync(_factory);
        const string csv = "Company,Job title,Status\r\nFine Co,Dev,Applied\r\nBroken Co,Dev,NotAStatus\r\n";

        var response = await UploadAsync(user.Client, "/Applications/Import", "/Applications/Import", Encoding.UTF8.GetBytes(csv));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("Nothing was imported", html, StringComparison.Ordinal);
        Assert.Contains("Row 3", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Fine Co", await user.Client.GetStringAsync("/Applications"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Hostile_uploads_are_refused()
    {
        var user = await TestUsers.CreateAsync(_factory);

        var binary = await UploadAsync(user.Client, "/Applications/Import", "/Applications/Import", [0x50, 0x4B, 0x03, 0x04, 0x00, 0x00, 0x01]);
        Assert.Equal(HttpStatusCode.OK, binary.StatusCode);
        Assert.Contains("Nothing was imported", await binary.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var huge = await UploadAsync(user.Client, "/Applications/Import", "/Applications/Import", new byte[3 * 1024 * 1024]);
        Assert.True(huge.StatusCode is HttpStatusCode.RequestEntityTooLarge or HttpStatusCode.BadRequest or HttpStatusCode.OK);
        if (huge.StatusCode == HttpStatusCode.OK)
        {
            Assert.Contains("larger than", await huge.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        var empty = await UploadAsync(user.Client, "/Applications/Import", "/Applications/Import", []);
        Assert.Contains("Choose a CSV file", await empty.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        using var form = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes("Company,Job title\r\nX,Y\r\n")), "file", "x.csv" } };
        Assert.Equal(HttpStatusCode.BadRequest, (await user.Client.PostAsync("/Applications/Import", form)).StatusCode);

        Assert.DoesNotContain("X</a>", await user.Client.GetStringAsync("/Applications"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_template_downloads_and_is_importable()
    {
        var user = await TestUsers.CreateAsync(_factory);
        var template = await user.Client.GetByteArrayAsync("/Applications?handler=Template");
        var response = await UploadAsync(user.Client, "/Applications/Import", "/Applications/Import", template);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("Example Corp", await user.Client.GetStringAsync("/Applications"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Custom_fields_can_be_added_used_on_applications_and_exported()
    {
        var user = await TestUsers.CreateAsync(_factory);
        var add = await FormHelper.PostFormAsync(user.Client, "/Settings/CustomFields?handler=Add",
            new Dictionary<string, string> { ["Input.Name"] = "Stage", ["Input.Type"] = "Select", ["Input.Options"] = "Round one\nRound two" },
            tokenFromPath: "/Settings/CustomFields");
        Assert.Equal(HttpStatusCode.Redirect, add.StatusCode);
        var fieldId = FieldIdRegex().Match(await user.Client.GetStringAsync("/Settings/CustomFields")).Groups[1].Value;
        Assert.False(string.IsNullOrEmpty(fieldId));

        var form = await user.Client.GetStringAsync("/Applications/Create");
        Assert.Contains($"name=\"Input.CustomFields[{fieldId}]\"", form, StringComparison.Ordinal);
        Assert.Contains("<option value=\"Round two\"", form, StringComparison.Ordinal);

        var fields = AppFields("Custom Co");
        fields[$"Input.CustomFields[{fieldId}]"] = "Round two";
        var create = await FormHelper.PostFormAsync(user.Client, "/Applications/Create", fields);
        Assert.Equal(HttpStatusCode.Redirect, create.StatusCode);

        var details = await user.Client.GetStringAsync(create.Headers.Location!.OriginalString);
        Assert.Contains("<dt>Stage</dt><dd>Round two</dd>", details, StringComparison.Ordinal);

        var csv = Encoding.UTF8.GetString(await user.Client.GetByteArrayAsync("/Applications?handler=Export"));
        Assert.Contains(",Stage", csv, StringComparison.Ordinal);
        Assert.Contains("Round two", csv, StringComparison.Ordinal);

        var bad = AppFields("Bad Custom Co");
        bad[$"Input.CustomFields[{fieldId}]"] = "Round nine";
        var rejected = await FormHelper.PostFormAsync(user.Client, "/Applications/Create", bad);
        Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
        Assert.Contains("one of the listed choices", await rejected.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_user_cannot_edit_delete_or_use_anothers_custom_field_through_the_pages()
    {
        var owner = await TestUsers.CreateAsync(_factory);
        var attacker = await TestUsers.CreateAsync(_factory);
        await FormHelper.PostFormAsync(owner.Client, "/Settings/CustomFields?handler=Add",
            new Dictionary<string, string> { ["Input.Name"] = "Private", ["Input.Type"] = "Text" }, tokenFromPath: "/Settings/CustomFields");
        var fieldId = FieldIdRegex().Match(await owner.Client.GetStringAsync("/Settings/CustomFields")).Groups[1].Value;

        Assert.DoesNotContain("Private", await attacker.Client.GetStringAsync("/Settings/CustomFields"), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await attacker.Client.GetAsync($"/Settings/CustomFields/Edit?id={fieldId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await FormHelper.PostFormAsync(attacker.Client, $"/Settings/CustomFields/Edit?id={fieldId}",
            new Dictionary<string, string> { ["id"] = fieldId, ["Input.Name"] = "Hijacked" }, tokenFromPath: "/Settings/CustomFields")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await FormHelper.PostFormAsync(attacker.Client, "/Settings/CustomFields?handler=Delete",
            new Dictionary<string, string> { ["id"] = fieldId }, tokenFromPath: "/Settings/CustomFields")).StatusCode);

        var smuggle = AppFields("Smuggler Co");
        smuggle[$"Input.CustomFields[{fieldId}]"] = "x";
        var response = await FormHelper.PostFormAsync(attacker.Client, "/Applications/Create", smuggle);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("Smuggler Co", await attacker.Client.GetStringAsync("/Applications"), StringComparison.Ordinal);

        Assert.Contains("Private", await owner.Client.GetStringAsync("/Settings/CustomFields"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Downloading_my_data_returns_a_zip_of_only_my_data()
    {
        var user = await TestUsers.CreateAsync(_factory);
        var other = await TestUsers.CreateAsync(_factory);
        await AddApplicationAsync(user.Client, AppFields("Zip Co"));
        await AddApplicationAsync(other.Client, AppFields("Foreign Co"));

        var response = await user.Client.GetAsync("/Account/Manage/Data?handler=Download");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/zip", response.Content.Headers.ContentType!.MediaType);
        using var archive = new ZipArchive(new MemoryStream(await response.Content.ReadAsByteArrayAsync()));
        using var reader = new StreamReader(archive.GetEntry("applications.csv")!.Open());
        var csv = await reader.ReadToEndAsync();
        Assert.Contains("Zip Co", csv, StringComparison.Ordinal);
        Assert.DoesNotContain("Foreign Co", csv, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Deleting_the_account_needs_the_password_and_confirmation_then_removes_everything()
    {
        var user = await TestUsers.CreateAsync(_factory);
        var bystander = await TestUsers.CreateAsync(_factory);
        await AddApplicationAsync(user.Client, AppFields("Doomed Co"));
        await AddApplicationAsync(bystander.Client, AppFields("Survivor Co"));
        // Company names are encrypted in the database now, so rows are counted per owner instead of by name.
        var userId = await UserIdAsync(user.Email);
        var bystanderId = await UserIdAsync(bystander.Email);
        Assert.Equal(1, await CountApplicationsAsync(userId));

        var wrongPassword = await FormHelper.PostFormAsync(user.Client, "/Account/Manage/DeleteAccount",
            new Dictionary<string, string> { ["Input.Password"] = "not the password", ["Input.Confirmation"] = "DELETE" });
        Assert.Equal(HttpStatusCode.OK, wrongPassword.StatusCode);
        Assert.Contains("not correct", await wrongPassword.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var noConfirm = await FormHelper.PostFormAsync(user.Client, "/Account/Manage/DeleteAccount",
            new Dictionary<string, string> { ["Input.Password"] = TestUsers.Password, ["Input.Confirmation"] = "delete" });
        Assert.Equal(HttpStatusCode.OK, noConfirm.StatusCode);
        Assert.Contains("Doomed Co", await user.Client.GetStringAsync("/Applications"), StringComparison.Ordinal);
        Assert.Equal(1, await CountUsersAsync(user.Email));

        var deleted = await FormHelper.PostFormAsync(user.Client, "/Account/Manage/DeleteAccount",
            new Dictionary<string, string> { ["Input.Password"] = TestUsers.Password, ["Input.Confirmation"] = "DELETE" });
        Assert.Equal(HttpStatusCode.Redirect, deleted.StatusCode);
        Assert.Equal("/Account/Deleted", PathOf(deleted));

        Assert.Equal(0, await CountUsersAsync(user.Email));
        Assert.Equal(0, await CountApplicationsAsync(userId));
        Assert.Equal(1, await CountApplicationsAsync(bystanderId));
        Assert.Contains(_factory.Mail.Sent, m => m.To == user.Email && m.TextBody.Contains("deleted", StringComparison.Ordinal));

        // The old session no longer works and the credentials no longer sign in.
        Assert.Equal(HttpStatusCode.Redirect, (await user.Client.GetAsync("/Applications")).StatusCode);
        using var again = _factory.CreateBrowser();
        var login = await FormHelper.PostFormAsync(again, "/Account/Login", new Dictionary<string, string> { ["Input.Email"] = user.Email, ["Input.Password"] = TestUsers.Password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Contains("Survivor Co", await bystander.Client.GetStringAsync("/Applications"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_new_pages_follow_the_security_rules()
    {
        var user = await TestUsers.CreateAsync(_factory);
        foreach (var path in new[] { "/Dashboard", "/Applications/Import", "/Settings/CustomFields", "/Account/Manage/Data", "/Account/Manage/DeleteAccount" })
        {
            var response = await user.Client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("no-store", response.Headers.GetValues("Cache-Control").Single());
            var html = await response.Content.ReadAsStringAsync();
            Assert.DoesNotMatch(@"<script(?![^>]*\bsrc=)", html);
            Assert.DoesNotContain("style=", html, StringComparison.Ordinal);
            Assert.DoesNotMatch(@"\son[a-z]+=", html);
        }
    }

    private async Task<int> CountUsersAsync(string email)
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().Users.CountAsync(u => u.Email == email);
    }

    private async Task<int> CountApplicationsAsync(string userId)
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().JobApplications.IgnoreQueryFilters().CountAsync(a => a.UserId == userId);
    }

    private async Task<string> UserIdAsync(string email)
    {
        using var scope = _factory.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email))!.Id;
    }

    [GeneratedRegex(@"/Settings/CustomFields/Edit\?id=([0-9a-fA-F-]{36})")]
    private static partial Regex FieldIdRegex();
}
