using JobTracker.Application.Email;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace JobTracker.Tests.Infrastructure;

/// <summary>Runs the real app against the test MariaDB with mail captured in memory.</summary>
public sealed class AppFactory(
    string connectionString,
    bool registrationEnabled = true,
    IReadOnlyDictionary<string, string>? settings = null,
    Action<IServiceCollection>? configureServices = null) : WebApplicationFactory<Program>
{
    private readonly string _keysPath = Path.Combine(Path.GetTempPath(), "jobtracker-test-keys-" + Guid.NewGuid().ToString("N"));

    public CapturingEmailTransport Mail { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Runtime", connectionString);
        builder.UseSetting("Email:FromAddress", "noreply@example.test");
        builder.UseSetting("Registration:Enabled", registrationEnabled ? "true" : "false");
        builder.UseSetting("DataProtection:KeysPath", _keysPath);
        // Generous by default so ordinary tests never trip the limiter. Rate limit tests override these.
        builder.UseSetting("RateLimiting:AuthPermitLimit", "1000");
        builder.UseSetting("RateLimiting:GlobalPermitLimit", "100000");
        builder.UseSetting("RateLimiting:ImportPermitLimit", "1000");
        builder.UseSetting("RateLimiting:EmailPerAddressLimit", "100");
        foreach (var (key, value) in settings ?? new Dictionary<string, string>())
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IEmailTransport>();
            services.AddSingleton<IEmailTransport>(Mail);
            configureServices?.Invoke(services);
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && Directory.Exists(_keysPath))
        {
            Directory.Delete(_keysPath, recursive: true);
        }
    }

    /// <summary>A client whose cookies live in a jar the test can read and edit.</summary>
    public (HttpClient Client, CookieJarHandler Jar) CreateJarBrowser()
    {
        var jar = new CookieJarHandler();
        var client = CreateDefaultClient(new Uri("https://localhost"), jar);
        client.DefaultRequestHeaders.Add("Origin", "https://localhost");
        return (client, jar);
    }

    public HttpClient CreateBrowser() => CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false,
        HandleCookies = true,
    });
}
