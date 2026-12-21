using System.Net;
using System.Text.RegularExpressions;
using JobTracker.Application.Identity;
using JobTracker.Data.Identity;
using JobTracker.Tests.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace JobTracker.Tests;

[Collection(MariaDbCollection.Name)]
public sealed partial class ExternalLoginTests(MariaDbFixture db) : IAsyncLifetime
{
    private const string Password = "correct horse battery staple";
    private readonly FakeProviderState _provider = new();
    private AppFactory _factory = null!;

    public Task InitializeAsync()
    {
        _factory = new AppFactory(db.ConnectionString, configureServices: services => FakeExternalHandler.Register(services, _provider));
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private static string NewEmail() => $"user-{Guid.NewGuid():N}@example.test";

    private async Task<T> WithUsersAsync<T>(Func<UserManager<ApplicationUser>, Task<T>> action)
    {
        using var scope = _factory.Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>());
    }

    /// <summary>Walks start -> provider -> callback by hand and returns the callback's final response.</summary>
    private static async Task<HttpResponseMessage> RunProviderFlowAsync(HttpClient client, string startUrl)
    {
        var start = await client.GetAsync(startUrl);
        Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);
        var provider = await client.GetAsync(start.Headers.Location!);
        Assert.Equal(HttpStatusCode.Redirect, provider.StatusCode);
        return await client.GetAsync(provider.Headers.Location!);
    }

    private static string LocationPath(HttpResponseMessage response)
    {
        var location = response.Headers.Location!;
        return location.IsAbsoluteUri ? location.PathAndQuery : location.OriginalString;
    }

    private static async Task<string> EnrollAuthenticatorAsync(HttpClient client)
    {
        var page = await client.GetStringAsync("/Account/Manage/EnableAuthenticator");
        var key = KeyRegex().Match(page).Groups[1].Value;
        var response = await FormHelper.PostFormAsync(client, "/Account/Manage/EnableAuthenticator",
            new Dictionary<string, string> { ["Input.Code"] = Totp.Code(key) });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return key;
    }

    [Fact]
    public async Task New_user_with_a_verified_provider_email_is_created_confirmed_and_signed_in_without_a_password()
    {
        var email = NewEmail();
        _provider.Email = email;
        using var client = _factory.CreateBrowser();

        var final = await RunProviderFlowAsync(client, "/Account/ExternalLogin?provider=Test");

        Assert.Equal(HttpStatusCode.Redirect, final.StatusCode);
        Assert.Equal("/", LocationPath(final));
        var (confirmed, hasPassword) = await WithUsersAsync(async um =>
        {
            var user = await um.FindByEmailAsync(email);
            return (user!.EmailConfirmed, await um.HasPasswordAsync(user));
        });
        Assert.True(confirmed);
        Assert.False(hasPassword);

        // Social sign in does not skip the second factor.
        var manage = await client.GetAsync("/Account/Manage");
        Assert.Equal("/Account/Manage/SecondFactor", LocationPath(manage));
    }

    [Fact]
    public async Task New_user_with_an_unverified_email_must_confirm_it_first()
    {
        var email = NewEmail();
        _provider.Email = email;
        _provider.EmailVerified = null;
        using var client = _factory.CreateBrowser();

        var first = await RunProviderFlowAsync(client, "/Account/ExternalLogin?provider=Test");
        Assert.Equal("/Account/RegisterConfirmation", LocationPath(first));
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/Account/Manage")).StatusCode);
        Assert.Equal("/Account/Login", new Uri(new Uri("https://localhost"), (await client.GetAsync("/Account/Manage")).Headers.Location!).AbsolutePath);

        var link = FormHelper.ExtractLink(_factory.Mail.Last(email).TextBody, "/Account/ConfirmEmail");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(link)).StatusCode);

        var second = await RunProviderFlowAsync(client, "/Account/ExternalLogin?provider=Test");
        Assert.Equal("/", LocationPath(second));
    }

    [Fact]
    public async Task A_verified_provider_email_links_to_the_matching_confirmed_account()
    {
        var email = NewEmail();
        await WithUsersAsync(async um => (await um.CreateAsync(new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true }, Password)).Succeeded);
        _provider.Email = email;
        using var client = _factory.CreateBrowser();

        var final = await RunProviderFlowAsync(client, "/Account/ExternalLogin?provider=Test");

        Assert.Equal("/", LocationPath(final));
        var logins = await WithUsersAsync(async um => await um.GetLoginsAsync((await um.FindByEmailAsync(email))!));
        Assert.Single(logins);
        Assert.Equal("Test", logins[0].LoginProvider);
    }

    [Fact]
    public async Task An_unverified_provider_email_never_links_to_an_existing_account()
    {
        var email = NewEmail();
        await WithUsersAsync(async um => (await um.CreateAsync(new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true }, Password)).Succeeded);
        _provider.Email = email;
        _provider.EmailVerified = "false";
        using var client = _factory.CreateBrowser();

        var final = await RunProviderFlowAsync(client, "/Account/ExternalLogin?provider=Test");

        Assert.Equal("/Account/RegisterConfirmation", LocationPath(final));
        Assert.Empty(await WithUsersAsync(async um => await um.GetLoginsAsync((await um.FindByEmailAsync(email))!)));
        Assert.Contains("tried to sign up", _factory.Mail.Last(email).Subject, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/Account/Manage")).StatusCode);
    }

    [Fact]
    public async Task A_verified_provider_email_takes_back_an_unconfirmed_squatter_account()
    {
        var email = NewEmail();
        await WithUsersAsync(async um => (await um.CreateAsync(new ApplicationUser { UserName = email, Email = email, EmailConfirmed = false }, Password)).Succeeded);
        _provider.Email = email;
        using var client = _factory.CreateBrowser();

        var final = await RunProviderFlowAsync(client, "/Account/ExternalLogin?provider=Test");
        Assert.Equal("/", LocationPath(final));

        var (confirmed, hasPassword) = await WithUsersAsync(async um =>
        {
            var user = (await um.FindByEmailAsync(email))!;
            return (user.EmailConfirmed, await um.HasPasswordAsync(user));
        });
        Assert.True(confirmed);
        Assert.False(hasPassword);

        // The squatter's password no longer works.
        using var attacker = _factory.CreateBrowser();
        var login = await FormHelper.PostFormAsync(attacker, "/Account/Login", new Dictionary<string, string> { ["Input.Email"] = email, ["Input.Password"] = Password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    [Fact]
    public async Task Reclaiming_an_account_also_removes_a_provider_login_the_squatter_linked()
    {
        var email = NewEmail();
        // The squatter signs up through a provider that does not verify email: an unconfirmed account with their login.
        _provider.Email = email;
        _provider.EmailVerified = null;
        _provider.Subject = "squatter-subject";
        using (var squatter = _factory.CreateBrowser())
        {
            Assert.Equal("/Account/RegisterConfirmation", LocationPath(await RunProviderFlowAsync(squatter, "/Account/ExternalLogin?provider=Test")));
        }

        Assert.Single(await WithUsersAsync(async um => await um.GetLoginsAsync((await um.FindByEmailAsync(email))!)));

        // The real owner proves the address through a provider that does verify it.
        _provider.EmailVerified = "true";
        _provider.Subject = "owner-subject";
        using (var owner = _factory.CreateBrowser())
        {
            Assert.Equal("/", LocationPath(await RunProviderFlowAsync(owner, "/Account/ExternalLogin?provider=Test")));
        }

        var logins = await WithUsersAsync(async um => await um.GetLoginsAsync((await um.FindByEmailAsync(email))!));
        Assert.Equal(["owner-subject"], logins.Select(l => l.ProviderKey).ToArray());

        // The squatter's identity no longer reaches the account.
        _provider.Subject = "squatter-subject";
        _provider.EmailVerified = null;
        using var again = _factory.CreateBrowser();
        var final = await RunProviderFlowAsync(again, "/Account/ExternalLogin?provider=Test");
        Assert.Equal("/Account/RegisterConfirmation", LocationPath(final));
        Assert.Equal(HttpStatusCode.Redirect, (await again.GetAsync("/Account/Manage")).StatusCode);
    }

    [Fact]
    public async Task Closed_registration_blocks_new_accounts_made_through_a_provider()
    {
        await using var closed = new AppFactory(db.ConnectionString, registrationEnabled: false,
            configureServices: services => FakeExternalHandler.Register(services, _provider));
        var email = NewEmail();
        _provider.Email = email;
        using var client = closed.CreateBrowser();

        var final = await RunProviderFlowAsync(client, "/Account/ExternalLogin?provider=Test");

        Assert.Equal("/Account/Login", LocationPath(final));
        using var scope = closed.Services.CreateScope();
        Assert.Null(await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(email));
    }

    [Fact]
    public async Task A_provider_that_gives_no_email_creates_nothing()
    {
        _provider.Email = null;
        using var client = _factory.CreateBrowser();

        var final = await RunProviderFlowAsync(client, "/Account/ExternalLogin?provider=Test");

        Assert.Equal("/Account/Login", LocationPath(final));
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/Account/Manage")).StatusCode);
    }

    [Fact]
    public async Task An_unknown_provider_is_refused()
    {
        using var client = _factory.CreateBrowser();
        var response = await client.GetAsync("/Account/ExternalLogin?provider=Nope");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Account/Login", LocationPath(response));
    }

    [Fact]
    public async Task Provider_buttons_appear_only_for_enabled_providers()
    {
        using var client = _factory.CreateBrowser();
        var html = await client.GetStringAsync("/Account/Login");
        Assert.Contains("provider=Test", html, StringComparison.Ordinal);
        Assert.DoesNotContain("provider=Google", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_provider_user_with_an_authenticator_app_must_enter_a_code()
    {
        var email = NewEmail();
        _provider.Email = email;
        using var client = _factory.CreateBrowser();

        await RunProviderFlowAsync(client, "/Account/ExternalLogin?provider=Test");
        var key = await EnrollAuthenticatorAsync(client);
        await FormHelper.PostFormAsync(client, "/Account/Logout", new Dictionary<string, string>(), tokenFromPath: "/Account/Logout");

        var again = await RunProviderFlowAsync(client, "/Account/ExternalLogin?provider=Test");
        Assert.StartsWith("/Account/LoginWith2fa", LocationPath(again), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/Account/Manage")).StatusCode);

        var code = await FormHelper.PostFormAsync(client, "/Account/LoginWith2fa", new Dictionary<string, string> { ["Input.Code"] = Totp.Code(key) }, tokenFromPath: "/Account/LoginWith2fa");
        Assert.Equal(HttpStatusCode.Redirect, code.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Account/Manage")).StatusCode);
    }

    [Fact]
    public async Task The_only_way_to_sign_in_cannot_be_removed()
    {
        var email = NewEmail();
        _provider.Email = email;
        using var client = _factory.CreateBrowser();
        await RunProviderFlowAsync(client, "/Account/ExternalLogin?provider=Test");
        await EnrollAuthenticatorAsync(client);

        var page = await client.GetStringAsync("/Account/Manage/ExternalLogins");
        var provider = ProviderKeyRegex().Match(page).Groups[1].Value;
        var response = await FormHelper.PostFormAsync(client, "/Account/Manage/ExternalLogins?handler=Remove",
            new Dictionary<string, string> { ["loginProvider"] = "Test", ["providerKey"] = provider }, tokenFromPath: "/Account/Manage/ExternalLogins");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);

        Assert.Contains("only way to sign in", await client.GetStringAsync("/Account/Manage/ExternalLogins"), StringComparison.Ordinal);
        Assert.Single(await WithUsersAsync(async um => await um.GetLoginsAsync((await um.FindByEmailAsync(email))!)));
    }

    [Fact]
    public async Task A_signed_in_user_can_link_and_remove_a_provider()
    {
        var email = NewEmail();
        await WithUsersAsync(async um => (await um.CreateAsync(new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true }, Password)).Succeeded);
        using var client = _factory.CreateBrowser();
        await FormHelper.PostFormAsync(client, "/Account/Login", new Dictionary<string, string> { ["Input.Email"] = email, ["Input.Password"] = Password });
        await EnrollAuthenticatorAsync(client);

        _provider.Email = "someone-else@example.test";
        var linkPage = await client.GetStringAsync("/Account/Manage/ExternalLogins");
        var linkHref = System.Net.WebUtility.HtmlDecode(LinkHrefRegex().Match(linkPage).Groups[1].Value);
        Assert.Contains("token=", linkHref, StringComparison.Ordinal);
        var linked = await RunProviderFlowAsync(client, linkHref);
        Assert.Equal(HttpStatusCode.Redirect, linked.StatusCode);
        Assert.Single(await WithUsersAsync(async um => await um.GetLoginsAsync((await um.FindByEmailAsync(email))!)));

        var page = await client.GetStringAsync("/Account/Manage/ExternalLogins");
        var providerKey = ProviderKeyRegex().Match(page).Groups[1].Value;
        await FormHelper.PostFormAsync(client, "/Account/Manage/ExternalLogins?handler=Remove",
            new Dictionary<string, string> { ["loginProvider"] = "Test", ["providerKey"] = providerKey }, tokenFromPath: "/Account/Manage/ExternalLogins");
        Assert.Empty(await WithUsersAsync(async um => await um.GetLoginsAsync((await um.FindByEmailAsync(email))!)));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Account/Manage")).StatusCode);
    }

    [Fact]
    public async Task Starting_a_link_without_the_page_token_is_refused()
    {
        var email = NewEmail();
        await WithUsersAsync(async um => (await um.CreateAsync(new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true }, Password)).Succeeded);
        using var client = _factory.CreateBrowser();
        await FormHelper.PostFormAsync(client, "/Account/Login", new Dictionary<string, string> { ["Input.Email"] = email, ["Input.Password"] = Password });
        await EnrollAuthenticatorAsync(client);

        // A link crafted by another site cannot carry the token, so no provider redirect happens.
        var forged = await client.GetAsync("/Account/Manage/ExternalLogins?handler=Link&provider=Test");
        Assert.Equal("/Account/Manage/ExternalLogins", LocationPath(forged));
        var garbage = await client.GetAsync("/Account/Manage/ExternalLogins?handler=Link&provider=Test&token=not-a-real-token");
        Assert.Equal("/Account/Manage/ExternalLogins", LocationPath(garbage));
        Assert.Empty(await WithUsersAsync(async um => await um.GetLoginsAsync((await um.FindByEmailAsync(email))!)));
    }

    [Fact]
    public async Task Linking_needs_a_full_session()
    {
        var email = NewEmail();
        await WithUsersAsync(async um => (await um.CreateAsync(new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true }, Password)).Succeeded);
        using var client = _factory.CreateBrowser();
        await FormHelper.PostFormAsync(client, "/Account/Login", new Dictionary<string, string> { ["Input.Email"] = email, ["Input.Password"] = Password });

        var response = await client.GetAsync("/Account/Manage/ExternalLogins?handler=Link&provider=Test&token=x");
        Assert.Equal("/Account/Manage/SecondFactor", LocationPath(response));
    }

    [Fact]
    public void No_provider_is_registered_without_credentials()
    {
        var schemes = BuildSchemes(new Dictionary<string, string?>());
        Assert.Empty(schemes);
    }

    [Fact]
    public void Each_provider_is_registered_when_its_credentials_exist()
    {
        var config = new Dictionary<string, string?>();
        foreach (var name in new[] { "Google", "Microsoft", "Facebook", "LinkedIn" })
        {
            config[$"Authentication:{name}:ClientId"] = "id-" + name;
            config[$"Authentication:{name}:ClientSecret"] = "secret-" + name;
        }

        var schemes = BuildSchemes(config);
        Assert.Equal(["Facebook", "Google", "LinkedIn", "Microsoft"], schemes.OrderBy(s => s, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void A_provider_with_only_half_its_credentials_stays_off()
    {
        var schemes = BuildSchemes(new Dictionary<string, string?> { ["Authentication:Google:ClientId"] = "only-an-id" });
        Assert.Empty(schemes);
    }

    [Fact]
    public void LinkedIn_uses_openid_connect_against_its_own_discovery_document()
    {
        var config = new Dictionary<string, string?>
        {
            ["Authentication:LinkedIn:ClientId"] = "id",
            ["Authentication:LinkedIn:ClientSecret"] = "secret",
        };
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddJobTrackerExternalLogins(new ConfigurationBuilder().AddInMemoryCollection(config).Build());
        using var provider = services.BuildServiceProvider();

        var options = provider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("LinkedIn");
        options.Validate("LinkedIn");
        Assert.Equal("https://www.linkedin.com/oauth", options.Authority);
        Assert.Equal("/signin-linkedin", options.CallbackPath.Value);
        Assert.Equal("code", options.ResponseType);
        Assert.Contains("email", options.Scope);
        Assert.False(options.MapInboundClaims);
    }

    private static List<string> BuildSchemes(Dictionary<string, string?> config)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddJobTrackerExternalLogins(new ConfigurationBuilder().AddInMemoryCollection(config).Build());
        using var provider = services.BuildServiceProvider();
        var schemes = provider.GetRequiredService<IAuthenticationSchemeProvider>().GetAllSchemesAsync().GetAwaiter().GetResult();
        return schemes.Select(s => s.Name).ToList();
    }

    [GeneratedRegex(@"Key: <code>([^<]+)</code>")]
    private static partial Regex KeyRegex();

    [GeneratedRegex("href=\"([^\"]*handler=Link[^\"]*)\"")]
    private static partial Regex LinkHrefRegex();

    [GeneratedRegex("name=\"providerKey\" value=\"([^\"]+)\"")]
    private static partial Regex ProviderKeyRegex();
}
