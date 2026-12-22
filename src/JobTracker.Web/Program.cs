using System.Net;
using JobTracker.Application.Identity;
using JobTracker.Data;
using JobTracker.Data.Security;
using JobTracker.Data.Extensions;
using JobTracker.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.HttpOverrides;

var builder = WebApplication.CreateBuilder(args);

var runtimeConnection = builder.Configuration.GetConnectionString("Runtime");
if (string.IsNullOrWhiteSpace(runtimeConnection))
{
    throw new InvalidOperationException(
        "ConnectionStrings:Runtime is not configured. Use 'dotnet user-secrets' in development or the " +
        "ConnectionStrings__Runtime environment variable in production.");
}

builder.Services.AddJobTrackerData(runtimeConnection);
builder.Services.AddJobTrackerIdentity(builder.Configuration);
builder.Services.AddJobTrackerEmail(builder.Configuration, builder.Environment);
builder.Services.AddJobTrackerRegistration(builder.Configuration);
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, HttpContextCurrentUser>();
builder.Services.AddJobTrackerApplications();
builder.Services.AddHostedService<JobTracker.Application.Reminders.FollowUpReminderWorker>();
// Encryption: the unlocked key of the signed-in user lives only in server memory (VaultSessionStore), reached through
// an opaque cookie. The DbContext asks the key provider for it on every read and write of an encrypted column.
builder.Services.AddScoped<VaultSessionAccessor>();
builder.Services.AddScoped<IVaultKeyProvider, HttpVaultKeyProvider>();
builder.Services.AddScoped<VaultSignIn>();

// Secure by default: the fallback policy (set in AddJobTrackerIdentity) requires a signed-in user whose session
// completed a second factor. Pages opt out with [AllowAnonymous], or [Authorize] for the 2FA enrollment pages.
builder.Services.AddSingleton<IAuthorizationMiddlewareResultHandler, TwoFactorAuthorizationResultHandler>();
builder.Services.AddJobTrackerDataProtection(builder.Configuration, builder.Environment);
builder.Services.AddJobTrackerRateLimiting();
builder.Services.AddHsts(o =>
{
    o.MaxAge = TimeSpan.FromDays(365);
    o.IncludeSubDomains = true;
});

builder.Services.AddRazorPages(o => o.ApplyVaultGateConventions())
    .AddMvcOptions(o => o.Filters.Add<VaultGateFilter>());

builder.Services.AddHealthChecks()
    .AddDbContextCheck<ApplicationDbContext>("database", tags: ["ready"]);

builder.Services.Configure<ReverseProxyOptions>(builder.Configuration.GetSection(ReverseProxyOptions.SectionName));
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
    o.ForwardLimit = 1;
    var proxy = builder.Configuration.GetSection(ReverseProxyOptions.SectionName).Get<ReverseProxyOptions>() ?? new();
    foreach (var cidr in proxy.KnownNetworks)
    {
        var parts = cidr.Split('/', 2);
        if (parts.Length != 2 || !IPAddress.TryParse(parts[0], out var prefix) || !int.TryParse(parts[1], out var length))
        {
            throw new InvalidOperationException($"ReverseProxy:KnownNetworks entry '{cidr}' is not valid CIDR notation.");
        }

        o.KnownIPNetworks.Add(new System.Net.IPNetwork(prefix, length));
    }
});

var app = builder.Build();

app.UseForwardedHeaders();
app.UseRequestLocalization(new RequestLocalizationOptions().SetDefaultCulture("en-US").AddSupportedCultures("en-US").AddSupportedUICultures("en-US"));
app.UseMiddleware<SecurityHeadersMiddleware>();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/Error", "?statusCode={0}");
app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapRazorPages();
app.MapPasskeyEndpoints();
app.MapHealthChecks("/healthz", new() { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/healthz/ready", new() { Predicate = r => r.Tags.Contains("ready") }).AllowAnonymous();

// Local development helper: "dotnet run --project src/JobTracker.Web -- --seed-demo" (see README).
if (args.Contains("--seed-demo", StringComparer.Ordinal))
{
    return await DemoDataSeeder.RunAsync(app.Services, app.Environment, Console.Out);
}

await app.RunAsync();
return 0;

/// <summary>Exposed so integration tests can use WebApplicationFactory.</summary>
public partial class Program;
