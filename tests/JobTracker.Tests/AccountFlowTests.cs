using System.Net;
using JobTracker.Tests.Infrastructure;

namespace JobTracker.Tests;

[Collection(MariaDbCollection.Name)]
public sealed class AccountFlowTests(MariaDbFixture db) : IAsyncLifetime
{
    private const string Password = "correct horse battery staple";
    private AppFactory _factory = null!;

    public Task InitializeAsync()
    {
        _factory = new AppFactory(db.ConnectionString);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private static string NewEmail() => $"user-{Guid.NewGuid():N}@example.test";

    private static Dictionary<string, string> RegisterFields(string email, string password = Password) => new()
    {
        ["Input.Email"] = email,
        ["Input.Password"] = password,
        ["Input.ConfirmPassword"] = password,
    };

    private static Dictionary<string, string> LoginFields(string email, string password) => new()
    {
        ["Input.Email"] = email,
        ["Input.Password"] = password,
    };

    private async Task<HttpClient> RegisterAndConfirmAsync(string email)
    {
        using var anonymous = _factory.CreateBrowser();
        var response = await FormHelper.PostFormAsync(anonymous, "/Account/Register", RegisterFields(email));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);

        var link = FormHelper.ExtractLink(_factory.Mail.Last(email).TextBody, "/Account/ConfirmEmail");
        var confirm = await anonymous.GetAsync(link);
        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
        Assert.Contains("Your email address is confirmed", await confirm.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        return _factory.CreateBrowser();
    }

    [Fact]
    public async Task Health_endpoints_report_healthy()
    {
        using var client = _factory.CreateBrowser();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/healthz")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/healthz/ready")).StatusCode);
    }

    [Fact]
    public async Task Pages_without_AllowAnonymous_redirect_to_login()
    {
        using var client = _factory.CreateBrowser();
        var response = await client.GetAsync("/Account/Logout");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Account/Login", response.Headers.Location!.AbsolutePath);
    }

    [Fact]
    public async Task Register_requires_confirmation_before_sign_in()
    {
        var email = NewEmail();
        using var client = _factory.CreateBrowser();

        var register = await FormHelper.PostFormAsync(client, "/Account/Register", RegisterFields(email));
        Assert.Equal("/Account/RegisterConfirmation", register.Headers.Location!.OriginalString);

        var before = await FormHelper.PostFormAsync(client, "/Account/Login", LoginFields(email, Password));
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        Assert.Contains("wrong", await before.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var link = FormHelper.ExtractLink(_factory.Mail.Last(email).TextBody, "/Account/ConfirmEmail");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(link)).StatusCode);

        var after = await FormHelper.PostFormAsync(client, "/Account/Login", LoginFields(email, Password));
        Assert.Equal(HttpStatusCode.Redirect, after.StatusCode);
        Assert.Equal("/", after.Headers.Location!.OriginalString);
        Assert.Contains(after.Headers, h => h.Key == "Set-Cookie");
    }

    [Fact]
    public async Task Duplicate_registration_does_not_reveal_the_account()
    {
        var email = NewEmail();
        using var first = await RegisterAndConfirmAsync(email);

        using var second = _factory.CreateBrowser();
        var response = await FormHelper.PostFormAsync(second, "/Account/Register", RegisterFields(email));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Account/RegisterConfirmation", response.Headers.Location!.OriginalString);
        Assert.Contains("tried to sign up", _factory.Mail.Last(email).Subject, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Weak_password_is_rejected()
    {
        using var client = _factory.CreateBrowser();
        var response = await FormHelper.PostFormAsync(client, "/Account/Register", RegisterFields(NewEmail(), "short"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("12 to 128 characters", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Failed_logins_use_one_generic_message_and_lock_the_account()
    {
        var email = NewEmail();
        using var client = await RegisterAndConfirmAsync(email);

        var unknown = await FormHelper.PostFormAsync(client, "/Account/Login", LoginFields(NewEmail(), "whatever whatever 1"));
        var unknownBody = await unknown.Content.ReadAsStringAsync();

        for (var i = 0; i < 5; i++)
        {
            await FormHelper.PostFormAsync(client, "/Account/Login", LoginFields(email, "wrong password number " + i));
        }

        var locked = await FormHelper.PostFormAsync(client, "/Account/Login", LoginFields(email, Password));
        Assert.Equal(HttpStatusCode.OK, locked.StatusCode);
        var lockedBody = await locked.Content.ReadAsStringAsync();

        const string message = "The email or password is wrong, the email is not confirmed yet, or the account is temporarily locked.";
        Assert.Contains(message, unknownBody, StringComparison.Ordinal);
        Assert.Contains(message, lockedBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Password_reset_changes_the_password()
    {
        var email = NewEmail();
        using var client = await RegisterAndConfirmAsync(email);
        const string newPassword = "a brand new long passphrase";

        var request = await FormHelper.PostFormAsync(client, "/Account/ForgotPassword", new Dictionary<string, string> { ["Input.Email"] = email });
        Assert.Equal(HttpStatusCode.OK, request.StatusCode);

        var link = FormHelper.ExtractLink(_factory.Mail.Last(email).TextBody, "/Account/ResetPassword");
        var path = new Uri(link).PathAndQuery;
        var code = System.Web.HttpUtility.ParseQueryString(new Uri(link).Query)["code"]!;
        var reset = await FormHelper.PostFormAsync(client, "/Account/ResetPassword", new Dictionary<string, string>
        {
            ["Input.Email"] = email,
            ["Input.Password"] = newPassword,
            ["Input.ConfirmPassword"] = newPassword,
            ["Input.Code"] = code,
        }, tokenFromPath: path);
        Assert.Contains("Your password was changed", await reset.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var oldLogin = await FormHelper.PostFormAsync(client, "/Account/Login", LoginFields(email, Password));
        Assert.Equal(HttpStatusCode.OK, oldLogin.StatusCode);
        var newLogin = await FormHelper.PostFormAsync(client, "/Account/Login", LoginFields(email, newPassword));
        Assert.Equal(HttpStatusCode.Redirect, newLogin.StatusCode);
    }

    [Fact]
    public async Task Forgot_password_for_unknown_email_looks_the_same_and_sends_nothing()
    {
        using var client = _factory.CreateBrowser();
        var email = NewEmail();
        var response = await FormHelper.PostFormAsync(client, "/Account/ForgotPassword", new Dictionary<string, string> { ["Input.Email"] = email });
        Assert.Contains("If that address has an account", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.DoesNotContain(_factory.Mail.Sent, m => m.To == email);
    }

    [Fact]
    public async Task Registration_kill_switch_hides_sign_up()
    {
        await using var closed = new AppFactory(db.ConnectionString, registrationEnabled: false);
        using var client = closed.CreateBrowser();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/Account/Register")).StatusCode);
    }

    [Fact]
    public async Task Open_redirect_in_return_url_is_ignored()
    {
        var email = NewEmail();
        using var client = await RegisterAndConfirmAsync(email);
        var fields = LoginFields(email, Password);
        fields["ReturnUrl"] = "https://evil.example/";
        var response = await FormHelper.PostFormAsync(client, "/Account/Login", fields);
        Assert.Equal("/", response.Headers.Location!.OriginalString);
    }
}
