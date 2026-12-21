using System.Net;
using System.Text.RegularExpressions;
using JobTracker.Tests.Infrastructure;

namespace JobTracker.Tests;

[Collection(MariaDbCollection.Name)]
public sealed partial class ApplicationsWebTests(MariaDbFixture db) : IAsyncLifetime
{
    private AppFactory _factory = null!;

    public Task InitializeAsync()
    {
        _factory = new AppFactory(db.ConnectionString);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private static Dictionary<string, string> AppFields(string company = "Acme", string title = "Engineer") => new()
    {
        ["Input.Company"] = company,
        ["Input.JobTitle"] = title,
        ["Input.Status"] = "Applied",
        ["Input.EmploymentType"] = "FullTime",
        ["Input.WorkArrangement"] = "Remote",
        ["Input.Location"] = "Austin",
        ["Input.Source"] = "LinkedIn",
        ["Input.DateApplied"] = "2026-03-14",
        ["Input.FollowUpDate"] = "2026-03-28",
    };

    private static async Task<Guid> CreateApplicationAsync(HttpClient client, string company = "Acme", string title = "Engineer")
    {
        var response = await FormHelper.PostFormAsync(client, "/Applications/Create", AppFields(company, title));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var match = IdRegex().Match(response.Headers.Location!.OriginalString);
        Assert.True(match.Success, "no id in redirect to details");
        return Guid.Parse(match.Groups[1].Value);
    }

    private static string PathOf(HttpResponseMessage response)
    {
        var location = response.Headers.Location!;
        return location.IsAbsoluteUri ? location.AbsolutePath : location.OriginalString.Split('?')[0];
    }

    [Fact]
    public async Task Signed_out_and_password_only_visitors_cannot_open_the_tracker()
    {
        using var anonymous = _factory.CreateBrowser();
        var response = await anonymous.GetAsync("/Applications");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Account/Login", PathOf(response));

        var email = $"user-{Guid.NewGuid():N}@example.test";
        await FormHelper.PostFormAsync(anonymous, "/Account/Register", new Dictionary<string, string>
        {
            ["Input.Email"] = email,
            ["Input.Password"] = TestUsers.Password,
            ["Input.ConfirmPassword"] = TestUsers.Password,
        });
        await anonymous.GetAsync(FormHelper.ExtractLink(_factory.Mail.Last(email).TextBody, "/Account/ConfirmEmail"));
        await FormHelper.PostFormAsync(anonymous, "/Account/Login", new Dictionary<string, string> { ["Input.Email"] = email, ["Input.Password"] = TestUsers.Password });
        foreach (var path in new[] { "/Applications", "/Applications/Create" })
        {
            Assert.Equal("/Account/Manage/SecondFactor", PathOf(await anonymous.GetAsync(path)));
        }
    }

    [Fact]
    public async Task A_user_can_add_view_edit_change_status_and_delete_an_application()
    {
        var user = await TestUsers.CreateAsync(_factory);
        var client = user.Client;
        var id = await CreateApplicationAsync(client, "Acme Corp", "Staff Engineer");

        var details = await client.GetStringAsync($"/Applications/Details?id={id}");
        Assert.Contains("Acme Corp", details, StringComparison.Ordinal);
        Assert.Contains("Staff Engineer", details, StringComparison.Ordinal);
        Assert.Contains("2026-03-14", details, StringComparison.Ordinal);
        Assert.Contains("Remote", details, StringComparison.Ordinal);

        var list = await client.GetStringAsync("/Applications");
        Assert.Contains("Acme Corp", list, StringComparison.Ordinal);

        var fields = AppFields("Acme Corp", "Principal Engineer");
        fields["Input.Status"] = "Interviewing";
        fields["id"] = id.ToString();
        var edit = await FormHelper.PostFormAsync(client, $"/Applications/Edit?id={id}", fields, tokenFromPath: $"/Applications/Edit?id={id}");
        Assert.Equal(HttpStatusCode.Redirect, edit.StatusCode);
        var edited = await client.GetStringAsync($"/Applications/Details?id={id}");
        Assert.Contains("Principal Engineer", edited, StringComparison.Ordinal);
        Assert.Contains("Interviewing", edited, StringComparison.Ordinal);

        var status = await FormHelper.PostFormAsync(client, $"/Applications/Details?id={id}&handler=Status",
            new Dictionary<string, string> { ["id"] = id.ToString(), ["status"] = "Offer" }, tokenFromPath: $"/Applications/Details?id={id}");
        Assert.Equal(HttpStatusCode.Redirect, status.StatusCode);
        Assert.Contains("badge badge-good\">Offer", await client.GetStringAsync($"/Applications/Details?id={id}"), StringComparison.Ordinal);

        var delete = await FormHelper.PostFormAsync(client, $"/Applications/Delete?id={id}",
            new Dictionary<string, string> { ["id"] = id.ToString() }, tokenFromPath: $"/Applications/Delete?id={id}");
        Assert.Equal(HttpStatusCode.Redirect, delete.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/Applications/Details?id={id}")).StatusCode);
        Assert.DoesNotContain("Acme Corp", await client.GetStringAsync("/Applications"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Invalid_forms_are_rejected_with_messages_and_save_nothing()
    {
        var user = await TestUsers.CreateAsync(_factory);

        var empty = AppFields(company: "", title: "");
        var response = await FormHelper.PostFormAsync(user.Client, "/Applications/Create", empty);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("field-error", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var badUrl = AppFields("Evil Co", "Dev");
        badUrl["Input.PostingUrl"] = "javascript:alert(1)";
        var bad = await FormHelper.PostFormAsync(user.Client, "/Applications/Create", badUrl);
        Assert.Equal(HttpStatusCode.OK, bad.StatusCode);
        Assert.Contains("http://", await bad.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var badPay = AppFields("Pay Co", "Dev");
        badPay["Input.PayMin"] = "200";
        badPay["Input.PayMax"] = "100";
        Assert.Equal(HttpStatusCode.OK, (await FormHelper.PostFormAsync(user.Client, "/Applications/Create", badPay)).StatusCode);

        var list = await user.Client.GetStringAsync("/Applications");
        Assert.Contains("No applications match", list, StringComparison.Ordinal);
    }

    [Fact]
    public async Task User_supplied_text_is_html_encoded_everywhere()
    {
        var user = await TestUsers.CreateAsync(_factory);
        const string payload = "<script>alert('x')</script><img src=x onerror=alert(1)>";
        var id = await CreateApplicationAsync(user.Client, payload, payload);
        await FormHelper.PostFormAsync(user.Client, $"/Applications/Details?id={id}&handler=AddContact",
            new Dictionary<string, string> { ["id"] = id.ToString(), ["Contact.Name"] = payload, ["Contact.Role"] = payload }, tokenFromPath: $"/Applications/Details?id={id}");
        await FormHelper.PostFormAsync(user.Client, $"/Applications/Details?id={id}&handler=AddInteraction",
            new Dictionary<string, string> { ["id"] = id.ToString(), ["Interaction.Type"] = "Note", ["Interaction.When"] = "2026-03-14T09:30", ["Interaction.TimezoneOffsetMinutes"] = "0", ["Interaction.Summary"] = payload }, tokenFromPath: $"/Applications/Details?id={id}");

        foreach (var path in new[] { "/Applications", $"/Applications/Details?id={id}", $"/Applications/Edit?id={id}" })
        {
            var html = await user.Client.GetStringAsync(path);
            Assert.DoesNotContain("<script>alert", html, StringComparison.Ordinal);
            Assert.DoesNotContain("<img src=x", html, StringComparison.Ordinal);
            Assert.Contains("&lt;script&gt;", html, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Contacts_and_the_timeline_work_end_to_end()
    {
        var user = await TestUsers.CreateAsync(_factory);
        var client = user.Client;
        var id = await CreateApplicationAsync(client);
        var detailsUrl = $"/Applications/Details?id={id}";

        var add = await FormHelper.PostFormAsync(client, $"{detailsUrl}&handler=AddContact",
            new Dictionary<string, string> { ["id"] = id.ToString(), ["Contact.Name"] = "Pat Recruiter", ["Contact.Role"] = "Recruiter", ["Contact.Email"] = "pat@acme.test", ["Contact.Phone"] = "555-0100", ["Contact.LinkedInUrl"] = "https://www.linkedin.com/in/pat" },
            tokenFromPath: detailsUrl);
        Assert.Equal(HttpStatusCode.Redirect, add.StatusCode);
        var page = await client.GetStringAsync(detailsUrl);
        Assert.Contains("Pat Recruiter", page, StringComparison.Ordinal);
        Assert.Contains("mailto:pat@acme.test", page, StringComparison.Ordinal);
        Assert.Contains("rel=\"noopener noreferrer nofollow\"", page, StringComparison.Ordinal);

        var contactId = ContactIdRegex().Match(page).Groups[1].Value;
        var edit = await FormHelper.PostFormAsync(client, $"/Applications/Contacts/Edit?applicationId={id}&id={contactId}",
            new Dictionary<string, string> { ["applicationId"] = id.ToString(), ["id"] = contactId, ["Input.Name"] = "Pat Renamed", ["Input.Email"] = "pat@acme.test" },
            tokenFromPath: $"/Applications/Contacts/Edit?applicationId={id}&id={contactId}");
        Assert.Equal(HttpStatusCode.Redirect, edit.StatusCode);
        Assert.Contains("Pat Renamed", await client.GetStringAsync(detailsUrl), StringComparison.Ordinal);

        // 09:30 in UTC-5 (JavaScript reports +300 minutes) is 14:30 UTC.
        await FormHelper.PostFormAsync(client, $"{detailsUrl}&handler=AddInteraction",
            new Dictionary<string, string> { ["id"] = id.ToString(), ["Interaction.Type"] = "Interview", ["Interaction.When"] = "2026-03-14T09:30", ["Interaction.TimezoneOffsetMinutes"] = "300", ["Interaction.Summary"] = "Technical round" },
            tokenFromPath: detailsUrl);
        var timeline = await client.GetStringAsync(detailsUrl);
        Assert.Contains("Technical round", timeline, StringComparison.Ordinal);
        Assert.Contains("datetime=\"2026-03-14T14:30:00.0000000Z\"", timeline, StringComparison.Ordinal);

        var interactionId = InteractionIdRegex().Match(timeline).Groups[1].Value;
        await FormHelper.PostFormAsync(client, $"{detailsUrl}&handler=DeleteInteraction",
            new Dictionary<string, string> { ["id"] = id.ToString(), ["interactionId"] = interactionId }, tokenFromPath: detailsUrl);
        await FormHelper.PostFormAsync(client, $"{detailsUrl}&handler=DeleteContact",
            new Dictionary<string, string> { ["id"] = id.ToString(), ["contactId"] = contactId }, tokenFromPath: detailsUrl);
        var empty = await client.GetStringAsync(detailsUrl);
        Assert.DoesNotContain("Technical round", empty, StringComparison.Ordinal);
        Assert.DoesNotContain("Pat Renamed", empty, StringComparison.Ordinal);
    }

    [Fact]
    public async Task List_search_filter_sort_and_paging_work_through_the_page()
    {
        var user = await TestUsers.CreateAsync(_factory);
        for (var i = 1; i <= 23; i++)
        {
            var fields = AppFields($"Company {i:00}", i % 2 == 0 ? "Data Engineer" : "Web Developer");
            fields["Input.Status"] = i % 5 == 0 ? "Offer" : "Applied";
            await FormHelper.PostFormAsync(user.Client, "/Applications/Create", fields);
        }

        var firstPage = await user.Client.GetStringAsync("/Applications?sort=Company&desc=false");
        Assert.Contains("23 applications", firstPage, StringComparison.Ordinal);
        Assert.Contains("Company 01", firstPage, StringComparison.Ordinal);
        Assert.DoesNotContain("Company 23", firstPage, StringComparison.Ordinal);
        Assert.Contains("Page 1 of 2", firstPage, StringComparison.Ordinal);

        var secondPage = await user.Client.GetStringAsync("/Applications?sort=Company&desc=false&pageNumber=2");
        Assert.Contains("Company 23", secondPage, StringComparison.Ordinal);
        Assert.DoesNotContain("Company 01", secondPage, StringComparison.Ordinal);

        Assert.Contains("4 applications", await user.Client.GetStringAsync("/Applications?status=Offer"), StringComparison.Ordinal);
        Assert.Contains("11 applications", await user.Client.GetStringAsync("/Applications?search=data"), StringComparison.Ordinal);
        Assert.Contains("No applications match", await user.Client.GetStringAsync("/Applications?search=zzzz"), StringComparison.Ordinal);

        // Garbage in the query string never breaks the page.
        Assert.Equal(HttpStatusCode.OK, (await user.Client.GetAsync("/Applications?status=Bogus&sort=Nope&pageNumber=-4&desc=maybe")).StatusCode);
    }

    [Fact]
    public async Task Posting_without_an_antiforgery_token_is_rejected()
    {
        var user = await TestUsers.CreateAsync(_factory);
        var response = await user.Client.PostAsync("/Applications/Create", new FormUrlEncodedContent(AppFields("No Token", "Dev")));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain("No Token", await user.Client.GetStringAsync("/Applications"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_quick_status_form_does_not_redirect_to_other_sites()
    {
        var user = await TestUsers.CreateAsync(_factory);
        var id = await CreateApplicationAsync(user.Client);
        var response = await FormHelper.PostFormAsync(user.Client, "/Applications?handler=Status",
            new Dictionary<string, string> { ["id"] = id.ToString(), ["status"] = "Offer", ["returnUrl"] = "https://evil.example/phish" }, tokenFromPath: "/Applications");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Applications", response.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task One_user_cannot_see_or_touch_another_users_records_through_any_page()
    {
        var owner = await TestUsers.CreateAsync(_factory);
        var attacker = await TestUsers.CreateAsync(_factory);
        var id = await CreateApplicationAsync(owner.Client, "Secret Corp", "Secret Role");
        var detailsUrl = $"/Applications/Details?id={id}";
        await FormHelper.PostFormAsync(owner.Client, $"{detailsUrl}&handler=AddContact",
            new Dictionary<string, string> { ["id"] = id.ToString(), ["Contact.Name"] = "Secret Contact" }, tokenFromPath: detailsUrl);
        await FormHelper.PostFormAsync(owner.Client, $"{detailsUrl}&handler=AddInteraction",
            new Dictionary<string, string> { ["id"] = id.ToString(), ["Interaction.Type"] = "Call", ["Interaction.When"] = "2026-03-14T09:30", ["Interaction.TimezoneOffsetMinutes"] = "0", ["Interaction.Summary"] = "Secret call" }, tokenFromPath: detailsUrl);
        var ownerPage = await owner.Client.GetStringAsync(detailsUrl);
        var contactId = ContactIdRegex().Match(ownerPage).Groups[1].Value;
        var interactionId = InteractionIdRegex().Match(ownerPage).Groups[1].Value;

        var a = attacker.Client;
        // Reading.
        foreach (var path in new[] { detailsUrl, $"/Applications/Edit?id={id}", $"/Applications/Delete?id={id}", $"/Applications/Contacts/Edit?applicationId={id}&id={contactId}" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await a.GetAsync(path)).StatusCode);
        }

        var attackerList = await a.GetStringAsync("/Applications");
        Assert.DoesNotContain("Secret Corp", attackerList, StringComparison.Ordinal);
        Assert.DoesNotContain("Secret Corp", await a.GetStringAsync("/Applications?search=Secret"), StringComparison.Ordinal);

        // Writing: every POST carries a valid antiforgery token from the attacker's own session.
        Assert.Equal(HttpStatusCode.NotFound, (await FormHelper.PostFormAsync(a, $"/Applications/Edit?id={id}", AppFields("Hijacked", "Hijacked"), tokenFromPath: "/Applications/Create")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await FormHelper.PostFormAsync(a, $"/Applications/Delete?id={id}", new Dictionary<string, string> { ["id"] = id.ToString() }, tokenFromPath: "/Applications/Create")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await FormHelper.PostFormAsync(a, $"{detailsUrl}&handler=Status", new Dictionary<string, string> { ["id"] = id.ToString(), ["status"] = "Rejected" }, tokenFromPath: "/Applications/Create")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await FormHelper.PostFormAsync(a, $"{detailsUrl}&handler=AddContact", new Dictionary<string, string> { ["id"] = id.ToString(), ["Contact.Name"] = "Intruder" }, tokenFromPath: "/Applications/Create")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await FormHelper.PostFormAsync(a, $"{detailsUrl}&handler=AddInteraction", new Dictionary<string, string> { ["id"] = id.ToString(), ["Interaction.When"] = "2026-03-14T09:30", ["Interaction.TimezoneOffsetMinutes"] = "0", ["Interaction.Summary"] = "Intruder" }, tokenFromPath: "/Applications/Create")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await FormHelper.PostFormAsync(a, $"{detailsUrl}&handler=DeleteContact", new Dictionary<string, string> { ["id"] = id.ToString(), ["contactId"] = contactId }, tokenFromPath: "/Applications/Create")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await FormHelper.PostFormAsync(a, $"{detailsUrl}&handler=DeleteInteraction", new Dictionary<string, string> { ["id"] = id.ToString(), ["interactionId"] = interactionId }, tokenFromPath: "/Applications/Create")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await FormHelper.PostFormAsync(a, $"/Applications/Contacts/Edit?applicationId={id}&id={contactId}", new Dictionary<string, string> { ["applicationId"] = id.ToString(), ["id"] = contactId, ["Input.Name"] = "Hijacked" }, tokenFromPath: "/Applications/Create")).StatusCode);

        // The quick status form on the list page names someone else's id: nothing changes.
        await FormHelper.PostFormAsync(a, "/Applications?handler=Status", new Dictionary<string, string> { ["id"] = id.ToString(), ["status"] = "Rejected" }, tokenFromPath: "/Applications");

        // Mix and match: a contact of the owner's named through the attacker's own application.
        var ownApp = await CreateApplicationAsync(a, "Own Corp", "Own Role");
        Assert.Equal(HttpStatusCode.NotFound, (await a.GetAsync($"/Applications/Contacts/Edit?applicationId={ownApp}&id={contactId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await FormHelper.PostFormAsync(a, $"/Applications/Details?id={ownApp}&handler=DeleteContact", new Dictionary<string, string> { ["id"] = ownApp.ToString(), ["contactId"] = contactId }, tokenFromPath: $"/Applications/Details?id={ownApp}")).StatusCode);

        // Everything is exactly as the owner left it.
        var after = await owner.Client.GetStringAsync(detailsUrl);
        Assert.Contains("Secret Corp", after, StringComparison.Ordinal);
        Assert.Contains("Secret Contact", after, StringComparison.Ordinal);
        Assert.Contains("Secret call", after, StringComparison.Ordinal);
        Assert.DoesNotContain("Hijacked", after, StringComparison.Ordinal);
        Assert.DoesNotContain("Intruder", after, StringComparison.Ordinal);
        Assert.Contains("class=\"badge\">Applied</span>", after, StringComparison.Ordinal);
        Assert.DoesNotContain("badge-bad\">Rejected", after, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_forms_post_the_field_names_the_pages_actually_bind()
    {
        // The other tests post names by hand. This one reads the names out of the real HTML, so a form whose
        // fields do not reach the model (a wrong prefix) cannot slip through.
        var user = await TestUsers.CreateAsync(_factory);
        var id = await CreateApplicationAsync(user.Client);
        var names = (string html) => NameRegex().Matches(html).Select(m => m.Groups[1].Value).Where(n => n != "__RequestVerificationToken" && n != "__Invariant").ToList();

        foreach (var path in new[] { "/Applications/Create", $"/Applications/Edit?id={id}" })
        {
            var fields = names(await user.Client.GetStringAsync(path));
            Assert.Contains("Input.Company", fields);
            Assert.Contains("Input.JobTitle", fields);
            Assert.Contains("Input.PostingUrl", fields);
            Assert.Contains("Input.FollowUpDate", fields);
            Assert.All(fields.Where(n => n != "id"), n => Assert.StartsWith("Input.", n, StringComparison.Ordinal));
        }

        var details = names(await user.Client.GetStringAsync($"/Applications/Details?id={id}"));
        Assert.Contains("Contact.Name", details);
        Assert.Contains("Contact.LinkedInUrl", details);
        Assert.Contains("Interaction.Summary", details);
        Assert.Contains("Interaction.When", details);
        Assert.Contains("Interaction.TimezoneOffsetMinutes", details);

        // Submitting only what the form shows, as a browser would, creates and shows the application.
        var form = await user.Client.GetStringAsync("/Applications/Create");
        var posted = new Dictionary<string, string> { ["Input.Company"] = "Browser Co", ["Input.JobTitle"] = "Tester", ["Input.Status"] = "Saved", ["Input.EmploymentType"] = "PartTime", ["Input.WorkArrangement"] = "Hybrid" };
        Assert.All(posted.Keys, key => Assert.Contains($"name=\"{key}\"", form, StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.Redirect, (await FormHelper.PostFormAsync(user.Client, "/Applications/Create", posted)).StatusCode);
        Assert.Contains("Browser Co", await user.Client.GetStringAsync("/Applications"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Validation_messages_appear_next_to_the_right_fields()
    {
        var user = await TestUsers.CreateAsync(_factory);
        var fields = AppFields("Evil Co", "Dev");
        fields["Input.PostingUrl"] = "javascript:alert(1)";
        var response = await FormHelper.PostFormAsync(user.Client, "/Applications/Create", fields);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Matches(@"data-valmsg-for=""Input\.PostingUrl""[^>]*>[^<]*http", html);

        var noName = await FormHelper.PostFormAsync(user.Client, "/Applications/Create", AppFields("", "Dev"));
        Assert.Matches(@"data-valmsg-for=""Input\.Company""[^>]*>[^<]*required", await noName.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Tracker_pages_follow_the_security_rules()
    {
        var user = await TestUsers.CreateAsync(_factory);
        var id = await CreateApplicationAsync(user.Client);
        foreach (var path in new[] { "/Applications", "/Applications/Create", $"/Applications/Details?id={id}", $"/Applications/Edit?id={id}" })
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

    [GeneratedRegex(@"<(?:input|select|textarea)[^>]*\sname=""([^""]+)""")]
    private static partial Regex NameRegex();

    [GeneratedRegex(@"[?&]id=([0-9a-fA-F-]{36})")]
    private static partial Regex IdRegex();

    [GeneratedRegex(@"name=""contactId"" value=""([0-9a-fA-F-]{36})""")]
    private static partial Regex ContactIdRegex();

    [GeneratedRegex(@"name=""interactionId"" value=""([0-9a-fA-F-]{36})""")]
    private static partial Regex InteractionIdRegex();
}
