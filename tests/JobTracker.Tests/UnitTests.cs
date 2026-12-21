using System.Text.RegularExpressions;
using JobTracker.Application.Email;
using JobTracker.Application.Identity;
using JobTracker.Data.Identity;
using JobTracker.Tests.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace JobTracker.Tests;

public sealed class UnitTests
{
    [Fact]
    public async Task Email_html_encodes_links_and_text()
    {
        var transport = new CapturingEmailTransport();
        var sender = new AppEmailSender(transport, Microsoft.Extensions.Logging.Abstractions.NullLogger<AppEmailSender>.Instance);

        await sender.SendConfirmationLinkAsync(new ApplicationUser(), "a@example.test", "https://x.test/c?a=1&b=<script>");

        var sent = Assert.Single(transport.Sent);
        Assert.DoesNotContain("<script>", sent.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("&amp;b=&lt;script&gt;", sent.HtmlBody, StringComparison.Ordinal);
    }

    [Fact]
    public void Production_without_a_Resend_key_fails_at_startup()
    {
        var config = new ConfigurationBuilder().Build();
        var production = new TestHostEnvironment(Environments.Production);
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddJobTrackerEmail(config, production));
    }

    [Fact]
    public void Development_without_a_Resend_key_uses_the_console_transport()
    {
        var config = new ConfigurationBuilder().Build();
        var services = new ServiceCollection().AddJobTrackerEmail(config, new TestHostEnvironment(Environments.Development));
        Assert.Contains(services, d => d.ImplementationType == typeof(DevConsoleEmailTransport));
    }

    [Fact]
    public void Stylesheets_contain_no_literal_colors_outside_the_theme_file()
    {
        var css = Path.Combine(RepoRoot(), "src", "JobTracker.Web", "wwwroot", "css", "site.css");
        var text = File.ReadAllText(css);
        Assert.DoesNotMatch(new Regex(@"#[0-9a-fA-F]{3,8}\b|rgba?\(|hsla?\("), text);
    }

    [Fact]
    public void No_source_file_contains_an_em_dash()
    {
        var root = RepoRoot();
        var offenders = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}.git{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}artifacts{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => Path.GetExtension(f) is ".cs" or ".cshtml" or ".css" or ".js" or ".json" or ".md" or ".yml" or ".yaml")
            .Where(f => File.ReadAllText(f).Contains('\u2014', StringComparison.Ordinal))
            .ToList();
        Assert.Empty(offenders);
    }

    // Build output lives outside the repo, so locate the repo from this source file's own path.
    private static string RepoRoot([System.Runtime.CompilerServices.CallerFilePath] string sourceFile = "")
    {
        var dir = new FileInfo(sourceFile).Directory;
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "JobTracker.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    private sealed class TestHostEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }
}
