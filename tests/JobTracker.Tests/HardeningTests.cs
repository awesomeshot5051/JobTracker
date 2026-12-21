using System.Net;
using JobTracker.Application.Email;
using JobTracker.Application.Options;
using JobTracker.Application.Security;
using JobTracker.Tests.Infrastructure;
using JobTracker.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using System.Security.Claims;

namespace JobTracker.Tests;

[Collection(MariaDbCollection.Name)]
public sealed class HardeningTests(MariaDbFixture db)
{
    private static string NewEmail() => $"user-{Guid.NewGuid():N}@example.test";

    [Fact]
    public async Task Responses_carry_security_headers_and_dynamic_pages_are_not_cached()
    {
        await using var factory = new AppFactory(db.ConnectionString);
        using var client = factory.CreateBrowser();

        var page = await client.GetAsync("/Account/Login");
        Assert.Contains("default-src 'self'", page.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        Assert.Contains("script-src 'self'", page.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'none'", page.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        Assert.Equal("nosniff", page.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", page.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("no-referrer", page.Headers.GetValues("Referrer-Policy").Single());
        Assert.Equal("no-store", page.Headers.GetValues("Cache-Control").Single());

        var css = await client.GetAsync("/css/site.css");
        Assert.Equal(HttpStatusCode.OK, css.StatusCode);
        Assert.False(css.Headers.TryGetValues("Cache-Control", out var cache) && cache.Contains("no-store"));
    }

    [Fact]
    public async Task Pages_contain_no_inline_script_or_style_that_the_policy_would_block()
    {
        await using var factory = new AppFactory(db.ConnectionString);
        using var client = factory.CreateBrowser();
        foreach (var path in new[] { "/", "/Account/Login", "/Account/Register", "/Account/ForgotPassword" })
        {
            var html = await client.GetStringAsync(path);
            Assert.DoesNotMatch(@"<script(?![^>]*\bsrc=)", html);
            Assert.DoesNotContain("style=", html, StringComparison.Ordinal);
            Assert.DoesNotMatch(@"\son[a-z]+=", html);
        }
    }

    [Fact]
    public async Task Too_many_sign_in_attempts_from_one_address_get_429()
    {
        await using var factory = new AppFactory(db.ConnectionString, settings: new Dictionary<string, string>
        {
            ["RateLimiting:AuthPermitLimit"] = "3",
            ["RateLimiting:AuthWindowSeconds"] = "60",
        });
        using var client = factory.CreateBrowser();
        var fields = new Dictionary<string, string> { ["Input.Email"] = NewEmail(), ["Input.Password"] = "whatever whatever 1" };

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await FormHelper.PostFormAsync(client, "/Account/Login", fields)).StatusCode);
        }

        var blocked = await FormHelper.PostFormAsync(client, "/Account/Login", fields);
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        Assert.True(blocked.Headers.Contains("Retry-After"));

        // Reading the page is never limited.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Account/Login")).StatusCode);
    }

    [Fact]
    public async Task One_address_cannot_be_email_bombed_through_forgot_password()
    {
        await using var factory = new AppFactory(db.ConnectionString, settings: new Dictionary<string, string>
        {
            ["RateLimiting:EmailPerAddressLimit"] = "3",
        });
        using var client = factory.CreateBrowser();
        var email = NewEmail();

        await FormHelper.PostFormAsync(client, "/Account/Register", new Dictionary<string, string>
        {
            ["Input.Email"] = email,
            ["Input.Password"] = "correct horse battery staple",
            ["Input.ConfirmPassword"] = "correct horse battery staple",
        });
        var confirm = FormHelper.ExtractLink(factory.Mail.Last(email).TextBody, "/Account/ConfirmEmail");
        await client.GetAsync(confirm);

        // One email already went out for registration, so only two more are allowed.
        for (var i = 0; i < 5; i++)
        {
            var response = await FormHelper.PostFormAsync(client, "/Account/ForgotPassword", new Dictionary<string, string> { ["Input.Email"] = email });
            Assert.Contains("If that address has an account", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        Assert.Equal(3, factory.Mail.Sent.Count(m => m.To == email));
    }

    [Fact]
    public async Task Two_factor_handler_needs_the_mfa_claim()
    {
        var requirement = new TwoFactorRequirement();
        var handler = new TwoFactorHandler();

        AuthorizationHandlerContext Context(params Claim[] claims) =>
            new([requirement], new ClaimsPrincipal(new ClaimsIdentity(claims, "test")), null);

        var passwordOnly = Context(new Claim("amr", "pwd"));
        await handler.HandleAsync(passwordOnly);
        Assert.False(passwordOnly.HasSucceeded);

        var withMfa = Context(new Claim("amr", "pwd"), new Claim("amr", "mfa"));
        await handler.HandleAsync(withMfa);
        Assert.True(withMfa.HasSucceeded);
    }

    [Fact]
    public void Email_throttle_allows_the_limit_then_blocks_then_recovers()
    {
        var clock = new ManualClock();
        var throttle = new EmailThrottle(Options.Create(new RateLimitOptions { EmailPerAddressLimit = 2, EmailWindowMinutes = 10 }), clock);

        Assert.True(throttle.TryAcquire("a@example.test"));
        Assert.True(throttle.TryAcquire("A@Example.test "));
        Assert.False(throttle.TryAcquire("a@example.test"));
        Assert.True(throttle.TryAcquire("b@example.test"));

        clock.Advance(TimeSpan.FromMinutes(11));
        Assert.True(throttle.TryAcquire("a@example.test"));
    }

    [Fact]
    public void Authenticator_uri_and_qr_are_well_formed()
    {
        var uri = AuthenticatorSetup.BuildUri("me+test@example.test", "ABCDEFGH");
        Assert.Equal("otpauth://totp/JobTracker:me%2Btest%40example.test?secret=ABCDEFGH&issuer=JobTracker&digits=6", uri);
        Assert.Equal("abcd efgh", AuthenticatorSetup.FormatKey("ABCDEFGH"));

        var svg = AuthenticatorSetup.ToSvg(uri);
        Assert.StartsWith("<svg", svg, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", svg, StringComparison.Ordinal);
        Assert.DoesNotContain("style=", svg, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Data_protection_keys_are_written_to_the_configured_directory()
    {
        var path = Path.Combine(Path.GetTempPath(), "jobtracker-dp-" + Guid.NewGuid().ToString("N"));
        try
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["DataProtection:KeysPath"] = path }).Build();
            var services = new ServiceCollection().AddJobTrackerDataProtection(config, new FakeEnvironment(Environments.Production));
            await using var provider = services.BuildServiceProvider();

            var protector = provider.GetRequiredService<IDataProtectionProvider>().CreateProtector("test");
            Assert.Equal("hello", protector.Unprotect(protector.Protect("hello")));
            Assert.NotEmpty(Directory.GetFiles(path, "key-*.xml"));
        }
        finally
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
    }

    [Fact]
    public void Production_requires_a_data_protection_path()
    {
        var config = new ConfigurationBuilder().Build();
        Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection().AddJobTrackerDataProtection(config, new FakeEnvironment(Environments.Production)));
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class FakeEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }
}
