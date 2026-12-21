namespace JobTracker.Web.Infrastructure;

/// <summary>
/// Networks (CIDR notation) allowed to set X-Forwarded-* headers, for example the Docker network the
/// Cloudflare tunnel runs on. Empty means only loopback is trusted. Never trust all addresses.
/// </summary>
public sealed class ReverseProxyOptions
{
    public const string SectionName = "ReverseProxy";

    public List<string> KnownNetworks { get; set; } = [];
}
