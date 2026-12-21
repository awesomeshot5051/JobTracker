using System.Net;
using System.Text.RegularExpressions;
using JobTracker.Data.Identity;
using JobTracker.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace JobTracker.Tests;

[Collection(MariaDbCollection.Name)]
public sealed partial class PasskeyTests(MariaDbFixture db) : IAsyncLifetime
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

    private HttpClient NewBrowser()
    {
        var client = _factory.CreateBrowser();
        client.DefaultRequestHeaders.Add("Origin", "https://localhost");
        return client;
    }

    private async Task<(HttpClient Client, string Email)> PasswordSessionAsync()
    {
        var email = NewEmail();
        var client = NewBrowser();
        await FormHelper.PostFormAsync(client, "/Account/Register", new Dictionary<string, string>
        {
            ["Input.Email"] = email,
            ["Input.Password"] = Password,
            ["Input.ConfirmPassword"] = Password,
        });
        await client.GetAsync(FormHelper.ExtractLink(_factory.Mail.Last(email).TextBody, "/Account/ConfirmEmail"));
        var login = await FormHelper.PostFormAsync(client, "/Account/Login", new Dictionary<string, string> { ["Input.Email"] = email, ["Input.Password"] = Password });
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        return (client, email);
    }

    private static async Task<HttpResponseMessage> PostOptionsAsync(HttpClient client, string pagePath, string endpoint, bool withToken = true)
    {
        var html = await client.GetStringAsync(pagePath);
        var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        if (withToken)
        {
            var header = HeaderRegex().Match(html).Groups[1].Value;
            var token = TokenRegex().Match(html).Groups[1].Value;
            Assert.False(string.IsNullOrEmpty(token), $"no passkey antiforgery token on {pagePath}");
            request.Headers.Add(header, System.Net.WebUtility.HtmlDecode(token));
        }

        return await client.SendAsync(request);
    }

    /// <summary>Adds a passkey through the real endpoints. Returns the authenticator and the user handle.</summary>
    private static async Task<(SoftwareAuthenticator Authenticator, string UserHandle)> AddPasskeyAsync(HttpClient client, bool userVerified = true)
    {
        var authenticator = new SoftwareAuthenticator { UserVerified = userVerified };
        var optionsResponse = await PostOptionsAsync(client, "/Account/Manage/Passkeys", "/Account/PasskeyCreationOptions");
        Assert.Equal(HttpStatusCode.OK, optionsResponse.StatusCode);
        var (credential, userHandle) = authenticator.Register(await optionsResponse.Content.ReadAsStringAsync());

        var add = await FormHelper.PostFormAsync(client, "/Account/Manage/Passkeys?handler=Add",
            new Dictionary<string, string> { ["credentialJson"] = credential }, tokenFromPath: "/Account/Manage/Passkeys");
        Assert.Equal(HttpStatusCode.Redirect, add.StatusCode);
        return (authenticator, userHandle);
    }

    private static async Task SignOutAsync(HttpClient client) =>
        await FormHelper.PostFormAsync(client, "/Account/Logout", new Dictionary<string, string>(), tokenFromPath: "/Account/Logout");

    private static async Task<HttpResponseMessage> PasskeySignInAsync(HttpClient client, SoftwareAuthenticator authenticator, string userHandle)
    {
        var options = await PostOptionsAsync(client, "/Account/Login", "/Account/PasskeyRequestOptions");
        Assert.Equal(HttpStatusCode.OK, options.StatusCode);
        var credential = authenticator.Assert(await options.Content.ReadAsStringAsync(), userHandle);
        return await FormHelper.PostFormAsync(client, "/Account/Login?handler=Passkey",
            new Dictionary<string, string> { ["credentialJson"] = credential }, tokenFromPath: "/Account/Login");
    }

    [Fact]
    public async Task Adding_a_first_passkey_counts_as_the_second_factor()
    {
        var (client, _) = await PasswordSessionAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/Account/Manage")).StatusCode);

        using var _ = (await AddPasskeyAsync(client)).Authenticator;

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Account/Manage")).StatusCode);
        var list = await client.GetStringAsync("/Account/Manage/Passkeys");
        Assert.Contains("Passkey 1", list, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_passkey_that_was_not_user_verified_is_not_accepted()
    {
        var (client, _) = await PasswordSessionAsync();
        using var authenticator = new SoftwareAuthenticator { UserVerified = false };
        var optionsResponse = await PostOptionsAsync(client, "/Account/Manage/Passkeys", "/Account/PasskeyCreationOptions");
        var (credential, _) = authenticator.Register(await optionsResponse.Content.ReadAsStringAsync());

        await FormHelper.PostFormAsync(client, "/Account/Manage/Passkeys?handler=Add",
            new Dictionary<string, string> { ["credentialJson"] = credential }, tokenFromPath: "/Account/Manage/Passkeys");

        var list = await client.GetStringAsync("/Account/Manage/Passkeys");
        Assert.DoesNotContain("Passkey 1", list, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/Account/Manage")).StatusCode);
    }

    [Fact]
    public async Task A_passkey_signs_in_and_opens_the_app()
    {
        var (client, _) = await PasswordSessionAsync();
        var (authenticator, handle) = await AddPasskeyAsync(client);
        using var _ = authenticator;
        await SignOutAsync(client);
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/Account/Manage")).StatusCode);

        var response = await PasskeySignInAsync(client, authenticator, handle);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/", response.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Account/Manage")).StatusCode);
    }

    [Fact]
    public async Task A_passkey_assertion_without_user_verification_is_rejected()
    {
        var (client, _) = await PasswordSessionAsync();
        var (authenticator, handle) = await AddPasskeyAsync(client);
        using var _ = authenticator;
        await SignOutAsync(client);

        authenticator.UserVerified = false;
        var response = await PasskeySignInAsync(client, authenticator, handle);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("did not work", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/Account/Manage")).StatusCode);
    }

    [Fact]
    public async Task A_passkey_assertion_from_another_origin_is_rejected()
    {
        var (client, _) = await PasswordSessionAsync();
        var (authenticator, handle) = await AddPasskeyAsync(client);
        using var _ = authenticator;
        await SignOutAsync(client);

        using var phisher = new SoftwareAuthenticator();
        var options = await PostOptionsAsync(client, "/Account/Login", "/Account/PasskeyRequestOptions");
        var forged = new SoftwareAuthenticator { Origin = "https://evil.example" };
        // Same credential id and key are not needed: the origin check fails before the signature does.
        var credential = forged.Assert(await options.Content.ReadAsStringAsync(), handle);
        var response = await FormHelper.PostFormAsync(client, "/Account/Login?handler=Passkey",
            new Dictionary<string, string> { ["credentialJson"] = credential }, tokenFromPath: "/Account/Login");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/Account/Manage")).StatusCode);
    }

    [Fact]
    public async Task A_passkey_assertion_cannot_be_replayed()
    {
        var (client, _) = await PasswordSessionAsync();
        var (authenticator, handle) = await AddPasskeyAsync(client);
        using var _ = authenticator;
        await SignOutAsync(client);

        var options = await PostOptionsAsync(client, "/Account/Login", "/Account/PasskeyRequestOptions");
        var credential = authenticator.Assert(await options.Content.ReadAsStringAsync(), handle);
        var first = await FormHelper.PostFormAsync(client, "/Account/Login?handler=Passkey",
            new Dictionary<string, string> { ["credentialJson"] = credential }, tokenFromPath: "/Account/Login");
        Assert.Equal(HttpStatusCode.Redirect, first.StatusCode);
        await SignOutAsync(client);

        var replay = await FormHelper.PostFormAsync(client, "/Account/Login?handler=Passkey",
            new Dictionary<string, string> { ["credentialJson"] = credential }, tokenFromPath: "/Account/Login");
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/Account/Manage")).StatusCode);
    }

    [Fact]
    public async Task A_stolen_password_cannot_add_a_second_factor_once_a_passkey_exists()
    {
        var (owner, email) = await PasswordSessionAsync();
        var (authenticator, handle) = await AddPasskeyAsync(owner);
        using var _ = authenticator;

        // Attacker knows only the password.
        var attacker = NewBrowser();
        var login = await FormHelper.PostFormAsync(attacker, "/Account/Login", new Dictionary<string, string> { ["Input.Email"] = email, ["Input.Password"] = Password });
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);

        Assert.Equal("/Account/Manage/SecondFactor", (await attacker.GetAsync("/Account/Manage")).Headers.Location!.OriginalString);
        Assert.Equal("/Account/Manage/SecondFactor", (await attacker.GetAsync("/Account/Manage/EnableAuthenticator")).Headers.Location!.OriginalString);
        Assert.Equal("/Account/Manage/SecondFactor", (await attacker.GetAsync("/Account/Manage/Passkeys")).Headers.Location!.OriginalString);
        var options = await PostOptionsAsync(attacker, "/Account/Manage/SecondFactor", "/Account/PasskeyCreationOptions");
        Assert.Equal(HttpStatusCode.Forbidden, options.StatusCode);

        // The real owner proves the passkey on the second-step page and gets in.
        var requestOptions = await PostOptionsAsync(attacker, "/Account/Manage/SecondFactor", "/Account/PasskeyRequestOptions");
        var credential = authenticator.Assert(await requestOptions.Content.ReadAsStringAsync(), handle);
        var verify = await FormHelper.PostFormAsync(attacker, "/Account/Manage/SecondFactor?handler=Passkey",
            new Dictionary<string, string> { ["credentialJson"] = credential }, tokenFromPath: "/Account/Manage/SecondFactor");
        Assert.Equal(HttpStatusCode.Redirect, verify.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await attacker.GetAsync("/Account/Manage")).StatusCode);
    }

    [Fact]
    public async Task Another_users_passkey_does_not_satisfy_the_second_step()
    {
        var (owner, _) = await PasswordSessionAsync();
        var (otherAuthenticator, otherHandle) = await AddPasskeyAsync(owner);
        using var _ = otherAuthenticator;

        var (victim, _) = await PasswordSessionAsync();
        var requestOptions = await PostOptionsAsync(victim, "/Account/Manage/Passkeys", "/Account/PasskeyRequestOptions");
        var credential = otherAuthenticator.Assert(await requestOptions.Content.ReadAsStringAsync(), otherHandle);
        var response = await FormHelper.PostFormAsync(victim, "/Account/Manage/SecondFactor?handler=Passkey",
            new Dictionary<string, string> { ["credentialJson"] = credential }, tokenFromPath: "/Account/Manage/Passkeys");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await victim.GetAsync("/Account/Manage")).StatusCode);
    }

    [Fact]
    public async Task Passkeys_can_be_renamed_and_deleted()
    {
        var (client, _) = await PasswordSessionAsync();
        var (authenticator, _) = await AddPasskeyAsync(client);
        using var _ = authenticator;
        var id = Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlEncode(authenticator.CredentialId);

        await FormHelper.PostFormAsync(client, "/Account/Manage/Passkeys?handler=Rename",
            new Dictionary<string, string> { ["credentialId"] = id, ["name"] = "Work laptop" }, tokenFromPath: "/Account/Manage/Passkeys");
        Assert.Contains("Work laptop", await client.GetStringAsync("/Account/Manage/Passkeys"), StringComparison.Ordinal);

        await FormHelper.PostFormAsync(client, "/Account/Manage/Passkeys?handler=Delete",
            new Dictionary<string, string> { ["credentialId"] = id }, tokenFromPath: "/Account/Manage/Passkeys");
        Assert.DoesNotContain("Work laptop", await client.GetStringAsync("/Account/Manage/Passkeys"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Option_endpoints_require_a_valid_antiforgery_token_and_sign_in()
    {
        var (client, _) = await PasswordSessionAsync();
        var noToken = await PostOptionsAsync(client, "/Account/Manage/Passkeys", "/Account/PasskeyCreationOptions", withToken: false);
        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);

        var anonymous = NewBrowser();
        var response = await PostOptionsAsync(anonymous, "/Account/Login", "/Account/PasskeyCreationOptions");
        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);

        var noTokenRequest = await PostOptionsAsync(anonymous, "/Account/Login", "/Account/PasskeyRequestOptions", withToken: false);
        Assert.Equal(HttpStatusCode.BadRequest, noTokenRequest.StatusCode);
    }

    [Fact]
    public async Task A_user_with_a_passkey_and_no_authenticator_app_is_not_asked_to_enroll_one_after_a_password()
    {
        var (client, email) = await PasswordSessionAsync();
        var (authenticator, _) = await AddPasskeyAsync(client);
        using var _ = authenticator;
        await SignOutAsync(client);

        await FormHelper.PostFormAsync(client, "/Account/Login", new Dictionary<string, string> { ["Input.Email"] = email, ["Input.Password"] = Password });
        var page = await client.GetStringAsync("/Account/Manage/SecondFactor");
        Assert.Contains("Verify with a passkey", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Use an authenticator app", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_passkey_ceremony_started_in_another_session_cannot_be_used_to_verify_someone_elses_login()
    {
        // The attacker has their own account with a passkey.
        var (attackerBrowser, _) = await PasswordSessionAsync();
        var (attackerKey, attackerHandle) = await AddPasskeyAsync(attackerBrowser);
        using var _ = attackerKey;

        // The victim's password was stolen: a password-only session for an account with no factor yet.
        var victimEmail = NewEmail();
        var (victim, victimJar) = _factory.CreateJarBrowser();
        await FormHelper.PostFormAsync(victim, "/Account/Register", new Dictionary<string, string>
        {
            ["Input.Email"] = victimEmail,
            ["Input.Password"] = Password,
            ["Input.ConfirmPassword"] = Password,
        });
        await victim.GetAsync(FormHelper.ExtractLink(_factory.Mail.Last(victimEmail).TextBody, "/Account/ConfirmEmail"));
        await FormHelper.PostFormAsync(victim, "/Account/Login", new Dictionary<string, string> { ["Input.Email"] = victimEmail, ["Input.Password"] = Password });
        Assert.Equal(HttpStatusCode.Redirect, (await victim.GetAsync("/Account/Manage")).StatusCode);

        // The attacker asks for sign-in options anonymously, in their own browser, and signs with their own key.
        var (anonymous, anonymousJar) = _factory.CreateJarBrowser();
        var before = anonymousJar.Cookies.Keys.ToHashSet();
        var options = await PostOptionsAsync(anonymous, "/Account/Login", "/Account/PasskeyRequestOptions");
        var credential = attackerKey.Assert(await options.Content.ReadAsStringAsync(), attackerHandle);

        // ...then plants the resulting ceremony cookie into the victim's session and submits the assertion there.
        foreach (var cookie in anonymousJar.Cookies.Where(c => c.Key.Contains("Identity", StringComparison.Ordinal) || !before.Contains(c.Key)))
        {
            if (!cookie.Key.Contains("Antiforgery", StringComparison.Ordinal))
            {
                victimJar.Cookies[cookie.Key] = cookie.Value;
            }
        }

        var response = await FormHelper.PostFormAsync(victim, "/Account/Manage/SecondFactor?handler=Passkey",
            new Dictionary<string, string> { ["credentialJson"] = credential }, tokenFromPath: "/Account/Manage/Passkeys");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await victim.GetAsync("/Account/Manage")).StatusCode);
    }

    [Fact]
    public async Task A_registration_ceremony_started_for_another_user_cannot_add_a_passkey_to_this_account()
    {
        // Attacker A (full session) starts a registration and keeps the options and the ceremony cookie.
        var (attacker, attackerJar) = _factory.CreateJarBrowser();
        var attackerEmail = NewEmail();
        await FormHelper.PostFormAsync(attacker, "/Account/Register", new Dictionary<string, string>
        {
            ["Input.Email"] = attackerEmail,
            ["Input.Password"] = Password,
            ["Input.ConfirmPassword"] = Password,
        });
        await attacker.GetAsync(FormHelper.ExtractLink(_factory.Mail.Last(attackerEmail).TextBody, "/Account/ConfirmEmail"));
        await FormHelper.PostFormAsync(attacker, "/Account/Login", new Dictionary<string, string> { ["Input.Email"] = attackerEmail, ["Input.Password"] = Password });
        var options = await PostOptionsAsync(attacker, "/Account/Manage/Passkeys", "/Account/PasskeyCreationOptions");
        using var key = new SoftwareAuthenticator();
        var (credential, _) = key.Register(await options.Content.ReadAsStringAsync());

        // Victim has a password-only session (so adding a first factor is allowed) and receives the attacker's cookies.
        var victimEmail = NewEmail();
        var (victim, victimJar) = _factory.CreateJarBrowser();
        await FormHelper.PostFormAsync(victim, "/Account/Register", new Dictionary<string, string>
        {
            ["Input.Email"] = victimEmail,
            ["Input.Password"] = Password,
            ["Input.ConfirmPassword"] = Password,
        });
        await victim.GetAsync(FormHelper.ExtractLink(_factory.Mail.Last(victimEmail).TextBody, "/Account/ConfirmEmail"));
        await FormHelper.PostFormAsync(victim, "/Account/Login", new Dictionary<string, string> { ["Input.Email"] = victimEmail, ["Input.Password"] = Password });
        foreach (var cookie in attackerJar.Cookies.Where(c => c.Key.Contains("Identity", StringComparison.Ordinal) && !c.Key.Contains("Application", StringComparison.Ordinal)))
        {
            victimJar.Cookies[cookie.Key] = cookie.Value;
        }

        await FormHelper.PostFormAsync(victim, "/Account/Manage/Passkeys?handler=Add",
            new Dictionary<string, string> { ["credentialJson"] = credential }, tokenFromPath: "/Account/Manage/Passkeys");

        Assert.DoesNotContain("Passkey 1", await victim.GetStringAsync("/Account/Manage/Passkeys"), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await victim.GetAsync("/Account/Manage")).StatusCode);
    }

    [Fact]
    public async Task The_last_passkey_cannot_be_deleted_when_it_is_the_only_way_in()
    {
        var (client, email) = await PasswordSessionAsync();
        var (authenticator, handle) = await AddPasskeyAsync(client);
        using var _ = authenticator;

        // A passwordless account whose only sign-in method is this passkey.
        using (var scope = _factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.True((await users.RemovePasswordAsync((await users.FindByEmailAsync(email))!)).Succeeded);
        }

        await SignOutAsync(client);
        Assert.Equal(HttpStatusCode.Redirect, (await PasskeySignInAsync(client, authenticator, handle)).StatusCode);

        var id = Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlEncode(authenticator.CredentialId);
        await FormHelper.PostFormAsync(client, "/Account/Manage/Passkeys?handler=Delete",
            new Dictionary<string, string> { ["credentialId"] = id }, tokenFromPath: "/Account/Manage/Passkeys");

        var page = await client.GetStringAsync("/Account/Manage/Passkeys");
        Assert.Contains("only way to sign in", page, StringComparison.Ordinal);
        Assert.Contains("Passkey 1", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_passkey_sign_in_clears_earlier_failed_password_attempts()
    {
        var (client, email) = await PasswordSessionAsync();
        var (authenticator, handle) = await AddPasskeyAsync(client);
        using var _ = authenticator;
        await SignOutAsync(client);

        using var fail = NewBrowser();
        for (var i = 0; i < 2; i++)
        {
            await FormHelper.PostFormAsync(fail, "/Account/Login", new Dictionary<string, string> { ["Input.Email"] = email, ["Input.Password"] = "wrong password " + i });
        }

        int Failures()
        {
            using var scope = _factory.Services.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            return users.GetAccessFailedCountAsync(users.FindByEmailAsync(email).GetAwaiter().GetResult()!).GetAwaiter().GetResult();
        }

        Assert.Equal(2, Failures());
        Assert.Equal(HttpStatusCode.Redirect, (await PasskeySignInAsync(client, authenticator, handle)).StatusCode);
        Assert.Equal(0, Failures());
    }

    [Fact]
    public async Task Adding_a_passkey_emails_the_owner_a_security_notice()
    {
        var (client, email) = await PasswordSessionAsync();
        using var _ = (await AddPasskeyAsync(client)).Authenticator;
        Assert.Contains(_factory.Mail.Sent, m => m.To == email && m.Subject.Contains("Security change", StringComparison.Ordinal) && m.TextBody.Contains("passkey", StringComparison.Ordinal));
    }

    [GeneratedRegex("data-csrf-header=\"([^\"]+)\"")]
    private static partial Regex HeaderRegex();

    [GeneratedRegex("data-csrf-token=\"([^\"]+)\"")]
    private static partial Regex TokenRegex();
}
