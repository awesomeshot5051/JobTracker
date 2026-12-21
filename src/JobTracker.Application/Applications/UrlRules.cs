namespace JobTracker.Application.Applications;

public static class UrlRules
{
    /// <summary>Only http and https. Blocks javascript:, data:, and file: addresses that would be unsafe as links.</summary>
    public static bool IsHttpUrl(string value) =>
        Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        && !string.IsNullOrEmpty(uri.Host);
}
