using System.Net;
using JobTracker.Application.Identity;
using JobTracker.Data;
using JobTracker.Data.Extensions;
using JobTracker.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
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
builder.Services.AddJobTrackerIdentity();
builder.Services.AddJobTrackerEmail(builder.Configuration, builder.Environment);
builder.Services.AddJobTrackerRegistration(builder.Configuration);

builder.Services.AddAuthorization(o =>
{
    // Secure by default: every page and endpoint requires a signed-in user unless it opts out with [AllowAnonymous].
    o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
});

builder.Services.AddRazorPages();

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

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/Error", "?statusCode={0}");
app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();

app.MapRazorPages();
app.MapHealthChecks("/healthz", new() { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/healthz/ready", new() { Predicate = r => r.Tags.Contains("ready") }).AllowAnonymous();

await app.RunAsync();

/// <summary>Exposed so integration tests can use WebApplicationFactory.</summary>
public partial class Program;
