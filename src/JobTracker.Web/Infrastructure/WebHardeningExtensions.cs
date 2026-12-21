using System.Net;
using System.Threading.RateLimiting;
using JobTracker.Application.Options;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace JobTracker.Web.Infrastructure;

public static class WebHardeningExtensions
{
    public const string AuthPolicy = "auth";
    public const string ImportPolicy = "import";

    /// <summary>
    /// Persists Data Protection keys (they sign auth cookies and protect email tokens and antiforgery tokens).
    /// Without persistence every restart signs everyone out and invalidates pending email links.
    /// Production must set DataProtection:KeysPath to a mounted, private, backed up directory.
    /// </summary>
    public static IServiceCollection AddJobTrackerDataProtection(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var path = configuration["DataProtection:KeysPath"];
        if (string.IsNullOrWhiteSpace(path))
        {
            if (!environment.IsDevelopment())
            {
                throw new InvalidOperationException(
                    "DataProtection:KeysPath is not configured. Set it to a persistent, private directory " +
                    "(for example a Docker volume) with the DataProtection__KeysPath environment variable.");
            }

            path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JobTracker", "keys");
        }

        var directory = new DirectoryInfo(path);
        directory.Create();
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(directory.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        services.AddDataProtection()
            .SetApplicationName("JobTracker")
            .PersistKeysToFileSystem(directory);
        return services;
    }

    /// <summary>
    /// A per-client-IP limit on POSTs to the auth pages (the "auth" policy), plus a broad per-IP ceiling for
    /// everything except health checks. The client IP is only the real client when ReverseProxy:KnownNetworks
    /// is set, otherwise every visitor shares the proxy's address and one bucket.
    /// </summary>
    public static IServiceCollection AddJobTrackerRateLimiting(this IServiceCollection services)
    {
        services.AddRateLimiter(limiter =>
        {
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            limiter.OnRejected = async (context, cancellationToken) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter =
                        ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                context.HttpContext.Response.ContentType = "text/plain; charset=utf-8";
                await context.HttpContext.Response.WriteAsync("Too many requests. Please wait a moment and try again.", cancellationToken);
            };

            limiter.AddPolicy(AuthPolicy, context =>
            {
                var settings = context.RequestServices.GetRequiredService<IOptions<RateLimitOptions>>().Value;
                if (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method))
                {
                    return RateLimitPartition.GetNoLimiter("read");
                }

                return RateLimitPartition.GetFixedWindowLimiter(ClientKey(context), _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = settings.AuthPermitLimit,
                    Window = TimeSpan.FromSeconds(settings.AuthWindowSeconds),
                    QueueLimit = 0,
                });
            });

            limiter.AddPolicy(ImportPolicy, context =>
            {
                var settings = context.RequestServices.GetRequiredService<IOptions<RateLimitOptions>>().Value;
                if (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method))
                {
                    return RateLimitPartition.GetNoLimiter("read");
                }

                return RateLimitPartition.GetFixedWindowLimiter("import:" + ClientKey(context), _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = settings.ImportPermitLimit,
                    Window = TimeSpan.FromSeconds(settings.AuthWindowSeconds),
                    QueueLimit = 0,
                });
            });

            limiter.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            {
                if (context.Request.Path.StartsWithSegments("/healthz"))
                {
                    return RateLimitPartition.GetNoLimiter("health");
                }

                var settings = context.RequestServices.GetRequiredService<IOptions<RateLimitOptions>>().Value;
                return RateLimitPartition.GetFixedWindowLimiter(ClientKey(context), _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = settings.GlobalPermitLimit,
                    Window = TimeSpan.FromSeconds(settings.GlobalWindowSeconds),
                    QueueLimit = 0,
                });
            });
        });

        return services;
    }

    private static string ClientKey(HttpContext context) =>
        context.Connection.RemoteIpAddress?.ToString() ?? IPAddress.None.ToString();
}
