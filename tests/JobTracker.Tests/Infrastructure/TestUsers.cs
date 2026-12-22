using System.Net;
using System.Text.RegularExpressions;

namespace JobTracker.Tests.Infrastructure;

/// <summary>Signs up a brand new user all the way to a full session (confirmed email, authenticator app enrolled).</summary>
public static partial class TestUsers
{
    public const string Password = "correct horse battery staple";

    public sealed record Session(HttpClient Client, string Email, string AuthenticatorKey, string RecoveryKey);

    public static async Task<Session> CreateAsync(AppFactory factory, bool setUpVault = true)
    {
        var email = $"user-{Guid.NewGuid():N}@example.test";
        var client = factory.CreateBrowser();
        await FormHelper.PostFormAsync(client, "/Account/Register", new Dictionary<string, string>
        {
            ["Input.Email"] = email,
            ["Input.Password"] = Password,
            ["Input.ConfirmPassword"] = Password,
        });
        await client.GetAsync(FormHelper.ExtractLink(factory.Mail.Last(email).TextBody, "/Account/ConfirmEmail"));
        var login = await FormHelper.PostFormAsync(client, "/Account/Login", new Dictionary<string, string> { ["Input.Email"] = email, ["Input.Password"] = Password });
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);

        var page = await client.GetStringAsync("/Account/Manage/EnableAuthenticator");
        var key = KeyRegex().Match(page).Groups[1].Value;
        var enroll = await FormHelper.PostFormAsync(client, "/Account/Manage/EnableAuthenticator", new Dictionary<string, string> { ["Input.Code"] = Totp.Code(key) });
        Assert.Equal(HttpStatusCode.OK, enroll.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Account/Manage")).StatusCode);
        var recoveryKey = setUpVault ? await SetUpVaultAsync(client, Password) : "";
        return new Session(client, email, key, recoveryKey);
    }

    /// <summary>The two-step vault setup a new user does after enrolling the second factor. Returns the recovery key it showed.</summary>
    public static async Task<string> SetUpVaultAsync(HttpClient client, string password)
    {
        var step1 = await FormHelper.PostFormAsync(client, "/Vault/Setup", new Dictionary<string, string> { ["Input.Password"] = password });
        Assert.Equal(HttpStatusCode.OK, step1.StatusCode);
        var recoveryKey = RecoveryKeyRegex().Match(await step1.Content.ReadAsStringAsync()).Groups[1].Value;
        Assert.NotEmpty(recoveryKey);
        var step2 = await FormHelper.PostFormAsync(client, "/Vault/Setup?handler=Confirm", new Dictionary<string, string> { ["Input.RecoveryKey"] = recoveryKey }, tokenFromPath: "/Vault/Setup");
        Assert.Equal(HttpStatusCode.Redirect, step2.StatusCode);
        return recoveryKey;
    }

    [GeneratedRegex(@"class=""recovery-key""[^>]*>([^<]+)<")]
    private static partial Regex RecoveryKeyRegex();

    [GeneratedRegex(@"Key: <code>([^<]+)</code>")]
    private static partial Regex KeyRegex();
}
