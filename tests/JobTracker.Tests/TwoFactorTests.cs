using System.Net;
using System.Text.RegularExpressions;
using JobTracker.Tests.Infrastructure;

namespace JobTracker.Tests;

[Collection(MariaDbCollection.Name)]
public sealed partial class TwoFactorTests(MariaDbFixture db) : IAsyncLifetime
{
    private const string Password = "correct horse battery staple";
    private AppFactory _factory = null!;

    public Task InitializeAsync()
    {
        _factory = new AppFactory(db.ConnectionString);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    /// <summary>The path part of a redirect, whether the server sent a relative or absolute Location.</summary>
    private static string PathOf(HttpResponseMessage response)
    {
        var location = response.Headers.Location!;
        return location.IsAbsoluteUri ? location.AbsolutePath : location.OriginalString.Split('?')[0];
    }

    private static string NewEmail() => $"user-{Guid.NewGuid():N}@example.test";

    private static Dictionary<string, string> LoginFields(string email, string password) => new()
    {
        ["Input.Email"] = email,
        ["Input.Password"] = password,
    };

    /// <summary>Registers, confirms, and signs in with the password only (no second factor yet).</summary>
    private async Task<(HttpClient Client, string Email)> PasswordSessionAsync()
    {
        var email = NewEmail();
        var client = _factory.CreateBrowser();
        await FormHelper.PostFormAsync(client, "/Account/Register", new Dictionary<string, string>
        {
            ["Input.Email"] = email,
            ["Input.Password"] = Password,
            ["Input.ConfirmPassword"] = Password,
        });
        var link = FormHelper.ExtractLink(_factory.Mail.Last(email).TextBody, "/Account/ConfirmEmail");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(link)).StatusCode);
        var login = await FormHelper.PostFormAsync(client, "/Account/Login", LoginFields(email, Password));
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        return (client, email);
    }

    /// <summary>Enrolls an authenticator app and returns the shared key and the recovery codes.</summary>
    private static async Task<(string Key, List<string> Codes)> EnrollAsync(HttpClient client)
    {
        var page = await client.GetStringAsync("/Account/Manage/EnableAuthenticator");
        var key = KeyRegex().Match(page).Groups[1].Value;
        Assert.False(string.IsNullOrEmpty(key), "no shared key on the enrollment page");

        var response = await FormHelper.PostFormAsync(client, "/Account/Manage/EnableAuthenticator",
            new Dictionary<string, string> { ["Input.Code"] = Totp.Code(key) });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        var codes = CodeRegex().Matches(body).Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(10, codes.Count);
        return (key, codes);
    }

    private static async Task SignOutAsync(HttpClient client)
    {
        var response = await FormHelper.PostFormAsync(client, "/Account/Logout", new Dictionary<string, string>(), tokenFromPath: "/Account/Logout");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    }

    [Fact]
    public async Task User_without_a_second_factor_is_sent_to_enrollment()
    {
        var (client, _) = await PasswordSessionAsync();
        var response = await client.GetAsync("/Account/Manage");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Account/Manage/SecondFactor", response.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Enrolling_an_authenticator_emails_the_owner_a_security_notice()
    {
        var (client, email) = await PasswordSessionAsync();
        await EnrollAsync(client);
        Assert.Contains(_factory.Mail.Sent, m => m.To == email && m.Subject.Contains("Security change", StringComparison.Ordinal) && m.TextBody.Contains("authenticator", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Enrollment_page_renders_a_scriptless_qr_code()
    {
        var (client, _) = await PasswordSessionAsync();
        var page = await client.GetStringAsync("/Account/Manage/EnableAuthenticator");
        Assert.Contains("<svg", page, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"<script(?![^>]*\bsrc=)", page);
        Assert.DoesNotContain("style=", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Enrolling_unlocks_the_app_and_later_sign_ins_ask_for_a_code()
    {
        var (client, email) = await PasswordSessionAsync();
        var (key, _) = await EnrollAsync(client);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Account/Manage")).StatusCode);
        await SignOutAsync(client);

        var login = await FormHelper.PostFormAsync(client, "/Account/Login", LoginFields(email, Password));
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.Equal("/Account/LoginWith2fa", PathOf(login));

        // Half signed in (password only) must not open any page.
        var skip = await client.GetAsync("/Account/Manage");
        Assert.Equal(HttpStatusCode.Redirect, skip.StatusCode);
        Assert.Equal("/Account/Login", PathOf(skip));

        var second = await FormHelper.PostFormAsync(client, "/Account/LoginWith2fa", new Dictionary<string, string> { ["Input.Code"] = Totp.Code(key) });
        Assert.Equal(HttpStatusCode.Redirect, second.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Account/Manage")).StatusCode);
    }

    [Fact]
    public async Task Wrong_authenticator_code_is_rejected()
    {
        var (client, email) = await PasswordSessionAsync();
        await EnrollAsync(client);
        await SignOutAsync(client);
        await FormHelper.PostFormAsync(client, "/Account/Login", LoginFields(email, Password));

        var response = await FormHelper.PostFormAsync(client, "/Account/LoginWith2fa", new Dictionary<string, string> { ["Input.Code"] = "000000" }, tokenFromPath: "/Account/LoginWith2fa");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("not valid", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/Account/Manage")).StatusCode);
    }

    [Fact]
    public async Task A_recovery_code_signs_in_once()
    {
        var (client, email) = await PasswordSessionAsync();
        var (_, codes) = await EnrollAsync(client);
        await SignOutAsync(client);

        await FormHelper.PostFormAsync(client, "/Account/Login", LoginFields(email, Password));
        var first = await FormHelper.PostFormAsync(client, "/Account/LoginWithRecoveryCode",
            new Dictionary<string, string> { ["Input.RecoveryCode"] = codes[0] }, tokenFromPath: "/Account/LoginWithRecoveryCode");
        Assert.Equal(HttpStatusCode.Redirect, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Account/Manage")).StatusCode);
        await SignOutAsync(client);

        await FormHelper.PostFormAsync(client, "/Account/Login", LoginFields(email, Password));
        var reuse = await FormHelper.PostFormAsync(client, "/Account/LoginWithRecoveryCode",
            new Dictionary<string, string> { ["Input.RecoveryCode"] = codes[0] }, tokenFromPath: "/Account/LoginWithRecoveryCode");
        Assert.Equal(HttpStatusCode.OK, reuse.StatusCode);
        Assert.Contains("not valid", await reuse.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Resetting_the_authenticator_requires_enrolling_again()
    {
        var (client, _) = await PasswordSessionAsync();
        await EnrollAsync(client);

        var reset = await FormHelper.PostFormAsync(client, "/Account/Manage?handler=Reset", new Dictionary<string, string>(), tokenFromPath: "/Account/Manage");
        Assert.Equal(HttpStatusCode.Redirect, reset.StatusCode);

        var after = await client.GetAsync("/Account/Manage");
        Assert.Equal(HttpStatusCode.Redirect, after.StatusCode);
        Assert.Equal("/Account/Manage/SecondFactor", after.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Regenerating_recovery_codes_shows_ten_new_codes()
    {
        var (client, _) = await PasswordSessionAsync();
        var (_, original) = await EnrollAsync(client);

        var response = await FormHelper.PostFormAsync(client, "/Account/Manage?handler=Regenerate", new Dictionary<string, string>(), tokenFromPath: "/Account/Manage");
        var body = await response.Content.ReadAsStringAsync();
        var fresh = CodeRegex().Matches(body).Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(10, fresh.Count);
        Assert.Empty(fresh.Intersect(original));
    }

    [GeneratedRegex(@"Key: <code>([^<]+)</code>")]
    private static partial Regex KeyRegex();

    [GeneratedRegex(@"<li><code>([^<]+)</code></li>")]
    private static partial Regex CodeRegex();
}
