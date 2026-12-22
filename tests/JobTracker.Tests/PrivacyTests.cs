using System.Net;
using JobTracker.Data;
using JobTracker.Data.Domain;
using JobTracker.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace JobTracker.Tests;

/// <summary>The privacy page is a promise. These tests keep it honest: it must describe what the code actually does.</summary>
[Collection(MariaDbCollection.Name)]
public sealed class PrivacyTests(MariaDbFixture db)
{
    private static async Task<string> PageAsync(AppFactory factory)
    {
        using var anonymous = factory.CreateBrowser();
        var response = await anonymous.GetAsync("/Privacy");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.GetValues("Cache-Control").Single());
        var html = await response.Content.ReadAsStringAsync();
        Assert.DoesNotMatch(@"<script(?![^>]*\bsrc=)", html);
        Assert.DoesNotContain("style=", html, StringComparison.Ordinal);
        return html;
    }

    /// <summary>The visible words of the page, with markup removed and every run of whitespace (including line breaks) reduced to one space.</summary>
    private static string Text(string html) =>
        System.Text.RegularExpressions.Regex.Replace(
            System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(html, "<[^>]+>", " ")).Replace('\u2019', '\''),
            @"\s+", " ");

    [Fact]
    public async Task It_is_public_says_the_operator_cannot_read_the_content_and_states_its_limits()
    {
        await using var factory = new AppFactory(db.ConnectionString);

        var text = Text(await PageAsync(factory));

        Assert.Contains("cannot read it", text, StringComparison.Ordinal);
        Assert.Contains("AES-256-GCM", text, StringComparison.Ordinal);
        Assert.Contains("Argon2id", text, StringComparison.Ordinal);
        Assert.Contains("recovery key", text, StringComparison.Ordinal);
        Assert.Contains("no master key", text, StringComparison.Ordinal);
        Assert.Contains("no administrator override", text, StringComparison.Ordinal);
        Assert.Contains("open source", text, StringComparison.Ordinal);
        Assert.Contains("you cannot see the server it runs on", text, StringComparison.Ordinal);
        Assert.Contains("could, in principle, be changed to capture it", text, StringComparison.Ordinal);
        Assert.Contains("What is not encrypted", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_encrypted_column_is_named_on_the_page_so_a_new_one_cannot_be_forgotten()
    {
        await using var factory = new AppFactory(db.ConnectionString);
        var text = Text(await PageAsync(factory)).ToLowerInvariant();
        var phrases = new Dictionary<string, string>
        {
            ["JobApplication.Company"] = "company",
            ["JobApplication.JobTitle"] = "job title",
            ["JobApplication.PostingUrl"] = "posting link",
            ["JobApplication.Source"] = "source",
            ["JobApplication.Location"] = "location",
            ["JobApplication.PayData"] = "pay amounts",
            ["JobApplication.Notes"] = "notes",
            ["JobApplication.CustomFieldsJson"] = "custom field values",
            ["Contact.Name"] = "name",
            ["Contact.Role"] = "role",
            ["Contact.Email"] = "email",
            ["Contact.Phone"] = "phone",
            ["Contact.LinkedInUrl"] = "linkedin",
            ["Interaction.Summary"] = "timeline entry's text",
            ["CustomFieldDefinition.Name"] = "custom field values and names",
            ["CustomFieldDefinition.OptionsJson"] = "custom field values and names",
        };

        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var declared = new List<string>();
        foreach (var type in new[] { typeof(JobApplication), typeof(Contact), typeof(Interaction), typeof(CustomFieldDefinition) })
        {
            declared.AddRange(context.EncryptedPropertyNames(type).Select(p => $"{type.Name}.{p}"));
        }

        Assert.Equal(phrases.Keys.Order(StringComparer.Ordinal), declared.Order(StringComparer.Ordinal));
        Assert.All(phrases, p => Assert.True(text.Contains(p.Value, StringComparison.Ordinal), $"The privacy page does not mention {p.Key} (expected the words \"{p.Value}\")."));
    }

    [Fact]
    public async Task The_readable_data_is_listed_in_plain_words()
    {
        await using var factory = new AppFactory(db.ConnectionString);
        var text = Text(await PageAsync(factory)).ToLowerInvariant();

        foreach (var item in new[]
        {
            "account email address", "argon2id hash", "authenticator app's secret key", "passkeys' public keys", "social sign-in providers",
            "status, employment type, work arrangement", "the dates (applied, follow-up, created", "pay period and currency",
            "its type and when it happened", "how many", "size of what you saved", "that you signed in, and when",
        })
        {
            Assert.True(text.Contains(item, StringComparison.Ordinal), $"The privacy page does not list \"{item}\" as readable.");
        }
    }

    [Fact]
    public async Task It_states_what_the_reminder_email_contains_and_what_the_operator_configures()
    {
        await using var plain = new AppFactory(db.ConnectionString);
        var defaults = Text(await PageAsync(plain));
        Assert.Contains("never names a company, role, or contact", defaults, StringComparison.Ordinal);
        Assert.Contains("Ask the operator how long", defaults, StringComparison.Ordinal);
        Assert.Contains("Contact the person who runs this site", defaults, StringComparison.Ordinal);

        await using var configured = new AppFactory(db.ConnectionString, settings: new Dictionary<string, string>
        {
            ["Privacy:ContactEmail"] = "privacy@example.test",
            ["Privacy:BackupRetentionDays"] = "30",
            ["Privacy:SourceCodeUrl"] = "https://code.example.test/jobtracker",
        });
        var html = await PageAsync(configured);
        Assert.Contains("mailto:privacy@example.test", html, StringComparison.Ordinal);
        Assert.Contains("kept for <strong>30 days</strong>", html, StringComparison.Ordinal);
        Assert.Contains("href=\"https://code.example.test/jobtracker\"", html, StringComparison.Ordinal);
        Assert.Contains("rel=\"noopener noreferrer\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Ask the operator how long", Text(html), StringComparison.Ordinal);
    }

    [Fact]
    public async Task It_is_linked_from_every_page_footer_and_from_the_vault_setup()
    {
        await using var factory = new AppFactory(db.ConnectionString);
        using var anonymous = factory.CreateBrowser();
        foreach (var path in new[] { "/", "/Account/Login", "/Account/Register" })
        {
            Assert.Contains("href=\"/Privacy\"", await anonymous.GetStringAsync(path), StringComparison.Ordinal);
        }

        var user = await TestUsers.CreateAsync(factory, setUpVault: false);
        Assert.Contains("href=\"/Privacy\"", await user.Client.GetStringAsync("/Vault/Setup"), StringComparison.Ordinal);
    }
}
