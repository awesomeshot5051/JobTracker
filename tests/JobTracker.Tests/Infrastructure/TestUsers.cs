using System.Net;
using System.Text.RegularExpressions;

namespace JobTracker.Tests.Infrastructure;

/// <summary>Signs up a brand new user all the way to a full session (confirmed email, authenticator app enrolled).</summary>
public static partial class TestUsers
{
    public const string Password = "correct horse battery staple";

    public sealed record Session(HttpClient Client, string Email, string AuthenticatorKey);

    public static async Task<Session> CreateAsync(AppFactory factory)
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
        return new Session(client, email, key);
    }

    [GeneratedRegex(@"Key: <code>([^<]+)</code>")]
    private static partial Regex KeyRegex();
}
