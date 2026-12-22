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

    private static readonly string[] TextExtensions =
        [".cs", ".cshtml", ".css", ".js", ".json", ".md", ".yml", ".yaml", ".sql", ".sh", ".example", ".csproj", ".props", ".txt"];

    private static readonly string[] TextFileNames = ["Dockerfile", ".gitignore", ".editorconfig", "LICENSE"];

    private static bool IsGenerated(string path) =>
        path.Contains($"{Path.DirectorySeparatorChar}.git{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        || path.Contains($"{Path.DirectorySeparatorChar}artifacts{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        || path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        || path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        || path.Contains($"{Path.DirectorySeparatorChar}publish{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        || path.Contains($"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}", StringComparison.Ordinal);

    private static bool IsTextFile(string path) =>
        Array.IndexOf(TextExtensions, Path.GetExtension(path)) >= 0 || Array.IndexOf(TextFileNames, Path.GetFileName(path)) >= 0;

    [Fact]
    public void No_source_file_contains_an_em_dash()
    {
        var offenders = Directory.EnumerateFiles(RepoRoot(), "*", SearchOption.AllDirectories)
            .Where(f => !IsGenerated(f) && IsTextFile(f))
            .Where(f => File.ReadAllText(f).Contains('\u2014', StringComparison.Ordinal))
            .ToList();
        Assert.Empty(offenders);
    }

    /// <summary>Files git tracks (or would add) must never be secrets: env files, keys, certificates, or saved recovery codes.</summary>
    [Fact]
    public void Tracked_files_contain_no_secrets_or_recovery_codes()
    {
        var root = RepoRoot();
        var start = new System.Diagnostics.ProcessStartInfo("git", "ls-files --cached --others --exclude-standard")
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        string[] files;
        try
        {
            using var process = System.Diagnostics.Process.Start(start)!;
            files = process.StandardOutput.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
            process.WaitForExit();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return; // git is not installed here, so there is nothing to check against.
        }

        var forbiddenNames = new Regex(@"(^|/)\.env(\.[^/]*)?$|\.(pfx|pem|key|p12)$|(^|/)secrets\.json$|RAPI", RegexOptions.IgnoreCase);
        var codeLine = new Regex(@"^\s*[a-z0-9]{5}-[a-z0-9]{5}\s*$", RegexOptions.IgnoreCase);
        var problems = new List<string>();
        foreach (var file in files.Where(f => !f.EndsWith(".example", StringComparison.Ordinal)))
        {
            if (forbiddenNames.IsMatch(file))
            {
                problems.Add($"{file}: looks like a secret file");
                continue;
            }

            var full = Path.Combine(root, file);
            if (File.Exists(full) && IsTextFile(full) && File.ReadLines(full).Count(l => codeLine.IsMatch(l)) >= 3)
            {
                problems.Add($"{file}: looks like saved recovery codes");
            }
        }

        Assert.Empty(problems);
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
