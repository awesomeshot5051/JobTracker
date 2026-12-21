using JobTracker.Application.Email;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace JobTracker.Tests.Infrastructure;

/// <summary>Runs the real app against the test MariaDB with mail captured in memory.</summary>
public sealed class AppFactory(string connectionString, bool registrationEnabled = true) : WebApplicationFactory<Program>
{
    public CapturingEmailTransport Mail { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Runtime", connectionString);
        builder.UseSetting("Email:FromAddress", "noreply@example.test");
        builder.UseSetting("Registration:Enabled", registrationEnabled ? "true" : "false");
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IEmailTransport>();
            services.AddSingleton<IEmailTransport>(Mail);
        });
    }

    public HttpClient CreateBrowser() => CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false,
        HandleCookies = true,
    });
}
