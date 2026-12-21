using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Text;
using JobTracker.Application.Applications;
using JobTracker.Application.CustomFields;
using JobTracker.Data.Domain;
using JobTracker.Data.Identity;
using JobTracker.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JobTracker.Tests;

[Collection(MariaDbCollection.Name)]
public sealed class Phase5FixTests(MariaDbFixture db) : IAsyncLifetime
{
    private readonly FakeProviderState _provider = new();
    private TenantHarness _h = null!;
    private AppFactory _factory = null!;
    private string _user = "";

    public async Task InitializeAsync()
    {
        _h = new TenantHarness(db.ConnectionString);
        _user = await _h.CreateUserAsync();
        _factory = new AppFactory(db.ConnectionString, configureServices: services => FakeExternalHandler.Register(services, _provider));
    }

    public async Task DisposeAsync()
    {
        await _h.DisposeAsync();
        await _factory.DisposeAsync();
    }

    private Task<T> Run<T>(Func<IServiceProvider, Task<T>> action) => _h.AsAsync(_user, action);

    private static string PathOf(HttpResponseMessage response)
    {
        var location = response.Headers.Location!;
        return location.IsAbsoluteUri ? location.AbsolutePath : location.OriginalString.Split('?')[0];
    }

    [Fact]
    public async Task Editing_without_mentioning_a_custom_field_keeps_its_value_and_blank_clears_it()
    {
        var field = await Run(sp => sp.GetRequiredService<CustomFieldService>().CreateAsync(new CustomFieldInput { Name = "Referral", Type = CustomFieldType.Text }));
        var input = TenantHarness.SampleApplication();
        input.CustomFields[field.Id] = "Pat";
        var created = await Run(sp => sp.GetRequiredService<JobApplicationService>().CreateAsync(input));

        // A caller that knows nothing about custom fields must not wipe them.
        var plain = TenantHarness.SampleApplication("Renamed Co", "Role");
        Assert.True(await Run(sp => sp.GetRequiredService<JobApplicationService>().UpdateAsync(created.Id, plain)));
        var kept = CustomFieldValues.Parse((await Run(sp => sp.GetRequiredService<JobApplicationService>().GetAsync(created.Id)))!.CustomFieldsJson);
        Assert.Equal("Pat", kept[field.Id]);

        plain.CustomFields[field.Id] = "";
        Assert.True(await Run(sp => sp.GetRequiredService<JobApplicationService>().UpdateAsync(created.Id, plain)));
        Assert.Empty(CustomFieldValues.Parse((await Run(sp => sp.GetRequiredService<JobApplicationService>().GetAsync(created.Id)))!.CustomFieldsJson));
    }

    [Fact]
    public async Task A_select_value_that_is_no_longer_a_choice_survives_an_unrelated_edit_but_cannot_be_newly_chosen()
    {
        var field = await Run(sp => sp.GetRequiredService<CustomFieldService>().CreateAsync(new CustomFieldInput { Name = "Stage", Type = CustomFieldType.Select, Options = "Cold\nWarm" }));
        var input = TenantHarness.SampleApplication();
        input.CustomFields[field.Id] = "Cold";
        var created = await Run(sp => sp.GetRequiredService<JobApplicationService>().CreateAsync(input));

        // The user renames "Cold" to "Cold outreach" in settings.
        Assert.True(await Run(sp => sp.GetRequiredService<CustomFieldService>().UpdateAsync(field.Id, new CustomFieldInput { Name = "Stage", Type = CustomFieldType.Select, Options = "Cold outreach\nWarm" })));

        // Saving the application unchanged (the form posts the stored value back) still works...
        var edit = JobApplicationInput.From((await Run(sp => sp.GetRequiredService<JobApplicationService>().GetAsync(created.Id)))!);
        edit.Company = "Renamed";
        Assert.True(await Run(sp => sp.GetRequiredService<JobApplicationService>().UpdateAsync(created.Id, edit)));
        Assert.Equal("Cold", CustomFieldValues.Parse((await Run(sp => sp.GetRequiredService<JobApplicationService>().GetAsync(created.Id)))!.CustomFieldsJson)[field.Id]);

        // ...but a different invalid value is still refused.
        edit.CustomFields[field.Id] = "Frozen";
        await Assert.ThrowsAsync<ValidationException>(() => Run(sp => sp.GetRequiredService<JobApplicationService>().UpdateAsync(created.Id, edit)));
    }

    [Fact]
    public async Task Custom_date_fields_accept_the_same_formats_as_the_built_in_dates()
    {
        var field = await Run(sp => sp.GetRequiredService<CustomFieldService>().CreateAsync(new CustomFieldInput { Name = "Deadline", Type = CustomFieldType.Date }));
        var input = TenantHarness.SampleApplication();
        input.CustomFields[field.Id] = "3/14/2026";
        var created = await Run(sp => sp.GetRequiredService<JobApplicationService>().CreateAsync(input));
        Assert.Equal("2026-03-14", CustomFieldValues.Parse(created.CustomFieldsJson)[field.Id]);
    }

    [Fact]
    public async Task A_passwordless_account_must_confirm_deletion_by_email()
    {
        var email = $"user-{Guid.NewGuid():N}@example.test";
        _provider.Email = email;
        using var client = _factory.CreateBrowser();
        await RunProviderFlowAsync(client);
        var key = await EnrollAuthenticatorAsync(client);
        Assert.NotEmpty(key);

        var page = await client.GetStringAsync("/Account/Manage/DeleteAccount");
        Assert.Contains("Email me a confirmation link", page, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"Input.Password\"", page, StringComparison.Ordinal);

        // Typing DELETE alone, with no emailed token, deletes nothing.
        var noToken = await FormHelper.PostFormAsync(client, "/Account/Manage/DeleteAccount", new Dictionary<string, string> { ["Input.Confirmation"] = "DELETE" });
        Assert.Equal(HttpStatusCode.OK, noToken.StatusCode);
        Assert.Contains("not valid or has expired", await noToken.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(1, await CountUsersAsync(email));

        // A made-up token is refused too.
        var forged = await FormHelper.PostFormAsync(client, "/Account/Manage/DeleteAccount", new Dictionary<string, string> { ["Input.Confirmation"] = "DELETE", ["Input.Token"] = "Zm9yZ2Vk" });
        Assert.Contains("not valid or has expired", await forged.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(1, await CountUsersAsync(email));

        var send = await FormHelper.PostFormAsync(client, "/Account/Manage/DeleteAccount?handler=SendLink", new Dictionary<string, string>(), tokenFromPath: "/Account/Manage/DeleteAccount");
        Assert.Equal(HttpStatusCode.OK, send.StatusCode);
        var mail = _factory.Mail.Last(email);
        Assert.Contains("Confirm deleting", mail.Subject, StringComparison.Ordinal);
        var link = FormHelper.ExtractLink(mail.TextBody, "/Account/Manage/DeleteAccount");

        var form = await client.GetStringAsync(new Uri(link).PathAndQuery);
        Assert.Contains("name=\"Input.Token\"", form, StringComparison.Ordinal);
        var token = System.Web.HttpUtility.ParseQueryString(new Uri(link).Query)["token"]!;
        var deleted = await FormHelper.PostFormAsync(client, "/Account/Manage/DeleteAccount",
            new Dictionary<string, string> { ["Input.Confirmation"] = "DELETE", ["Input.Token"] = token }, tokenFromPath: new Uri(link).PathAndQuery);
        Assert.Equal(HttpStatusCode.Redirect, deleted.StatusCode);
        Assert.Equal(0, await CountUsersAsync(email));
    }

    [Fact]
    public async Task If_the_deletion_email_cannot_be_sent_the_user_is_told_instead_of_waiting()
    {
        var email = $"user-{Guid.NewGuid():N}@example.test";
        _provider.Email = email;
        using var client = _factory.CreateBrowser();
        await RunProviderFlowAsync(client);
        await EnrollAuthenticatorAsync(client);

        _factory.Mail.FailSends = true;
        var response = await FormHelper.PostFormAsync(client, "/Account/Manage/DeleteAccount?handler=SendLink", new Dictionary<string, string>(), tokenFromPath: "/Account/Manage/DeleteAccount");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("could not send the email", html, StringComparison.Ordinal);
        Assert.DoesNotContain("We emailed you a link", html, StringComparison.Ordinal);
        Assert.Equal(1, await CountUsersAsync(email));
    }

    [Fact]
    public async Task A_deletion_token_for_one_account_does_not_work_for_another()
    {
        var emailA = $"user-{Guid.NewGuid():N}@example.test";
        var emailB = $"user-{Guid.NewGuid():N}@example.test";
        _provider.Email = emailA;
        _provider.Subject = "subject-a";
        using var a = _factory.CreateBrowser();
        await RunProviderFlowAsync(a);
        await EnrollAuthenticatorAsync(a);
        _provider.Email = emailB;
        _provider.Subject = "subject-b";
        using var b = _factory.CreateBrowser();
        await RunProviderFlowAsync(b);
        await EnrollAuthenticatorAsync(b);

        await FormHelper.PostFormAsync(a, "/Account/Manage/DeleteAccount?handler=SendLink", new Dictionary<string, string>(), tokenFromPath: "/Account/Manage/DeleteAccount");
        var token = System.Web.HttpUtility.ParseQueryString(new Uri(FormHelper.ExtractLink(_factory.Mail.Last(emailA).TextBody, "/Account/Manage/DeleteAccount")).Query)["token"]!;

        var attempt = await FormHelper.PostFormAsync(b, "/Account/Manage/DeleteAccount", new Dictionary<string, string> { ["Input.Confirmation"] = "DELETE", ["Input.Token"] = token }, tokenFromPath: "/Account/Manage/DeleteAccount");
        Assert.Equal(HttpStatusCode.OK, attempt.StatusCode);
        Assert.Equal(1, await CountUsersAsync(emailB));
        Assert.Equal(1, await CountUsersAsync(emailA));
    }

    [Fact]
    public async Task A_broken_mail_server_does_not_turn_a_completed_deletion_into_an_error()
    {
        var user = await TestUsers.CreateAsync(_factory);
        _factory.Mail.FailSends = true;

        var deleted = await FormHelper.PostFormAsync(user.Client, "/Account/Manage/DeleteAccount",
            new Dictionary<string, string> { ["Input.Password"] = TestUsers.Password, ["Input.Confirmation"] = "DELETE" });

        Assert.Equal(HttpStatusCode.Redirect, deleted.StatusCode);
        Assert.Equal("/Account/Deleted", PathOf(deleted));
        Assert.Equal(0, await CountUsersAsync(user.Email));
    }

    [Fact]
    public async Task Uploads_have_their_own_rate_limit_separate_from_sign_in()
    {
        await using var limited = new AppFactory(db.ConnectionString, settings: new Dictionary<string, string> { ["RateLimiting:ImportPermitLimit"] = "2" });
        var user = await TestUsers.CreateAsync(limited);
        var csv = Encoding.UTF8.GetBytes("Company,Job title\r\nA,B\r\n");

        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(HttpStatusCode.Redirect, (await Upload(user.Client, csv)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await Upload(user.Client, csv)).StatusCode);

        // Signing in elsewhere is not affected by the upload limit.
        using var other = limited.CreateBrowser();
        var login = await FormHelper.PostFormAsync(other, "/Account/Login", new Dictionary<string, string> { ["Input.Email"] = user.Email, ["Input.Password"] = TestUsers.Password });
        Assert.NotEqual(HttpStatusCode.TooManyRequests, login.StatusCode);

        static async Task<HttpResponseMessage> Upload(HttpClient client, byte[] content)
        {
            var token = await FormHelper.GetTokenAsync(client, "/Applications/Import");
            using var form = new MultipartFormDataContent { { new StringContent(token), "__RequestVerificationToken" } };
            form.Add(new ByteArrayContent(content), "file", "jobs.csv");
            return await client.PostAsync("/Applications/Import", form);
        }
    }

    [Fact]
    public async Task A_mail_outage_does_not_break_sign_up_and_the_user_can_ask_again()
    {
        var email = $"user-{Guid.NewGuid():N}@example.test";
        using var client = _factory.CreateBrowser();
        _factory.Mail.FailSends = true;

        var register = await FormHelper.PostFormAsync(client, "/Account/Register", new Dictionary<string, string>
        {
            ["Input.Email"] = email,
            ["Input.Password"] = TestUsers.Password,
            ["Input.ConfirmPassword"] = TestUsers.Password,
        });
        Assert.Equal(HttpStatusCode.Redirect, register.StatusCode);
        Assert.Equal("/Account/RegisterConfirmation", PathOf(register));
        Assert.Equal(1, await CountUsersAsync(email));
        Assert.DoesNotContain(_factory.Mail.Sent, m => m.To == email);

        // Forgot password and resend behave the same way: no error, same page.
        var forgot = await FormHelper.PostFormAsync(client, "/Account/ForgotPassword", new Dictionary<string, string> { ["Input.Email"] = email });
        Assert.Equal(HttpStatusCode.OK, forgot.StatusCode);

        _factory.Mail.FailSends = false;
        var resend = await FormHelper.PostFormAsync(client, "/Account/ResendConfirmation", new Dictionary<string, string> { ["Input.Email"] = email });
        Assert.Equal(HttpStatusCode.OK, resend.StatusCode);
        Assert.Contains(_factory.Mail.Sent, m => m.To == email && m.Subject.Contains("Confirm", StringComparison.Ordinal));
    }

    private static async Task RunProviderFlowAsync(HttpClient client)
    {
        var start = await client.GetAsync("/Account/ExternalLogin?provider=Test");
        var provider = await client.GetAsync(start.Headers.Location!);
        var callback = await client.GetAsync(provider.Headers.Location!);
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
    }

    private static async Task<string> EnrollAuthenticatorAsync(HttpClient client)
    {
        var page = await client.GetStringAsync("/Account/Manage/EnableAuthenticator");
        var key = System.Text.RegularExpressions.Regex.Match(page, @"Key: <code>([^<]+)</code>").Groups[1].Value;
        var response = await FormHelper.PostFormAsync(client, "/Account/Manage/EnableAuthenticator", new Dictionary<string, string> { ["Input.Code"] = Totp.Code(key) });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return key;
    }

    private async Task<int> CountUsersAsync(string email)
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().Users.CountAsync(u => u.Email == email);
    }
}
