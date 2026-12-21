using System.Net;
using System.Text.RegularExpressions;

namespace JobTracker.Tests.Infrastructure;

/// <summary>Minimal "browser" helpers: fetch a page's antiforgery token and post a form with it.</summary>
public static partial class FormHelper
{
    public static async Task<string> GetTokenAsync(HttpClient client, string path)
    {
        var html = await client.GetStringAsync(path);
        var match = TokenRegex().Match(html);
        Assert.True(match.Success, $"No antiforgery token found on {path}");
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    public static async Task<HttpResponseMessage> PostFormAsync(
        HttpClient client, string path, IDictionary<string, string> fields, string? tokenFromPath = null)
    {
        var token = await GetTokenAsync(client, tokenFromPath ?? path);
        var data = new Dictionary<string, string>(fields) { ["__RequestVerificationToken"] = token };
        return await client.PostAsync(path, new FormUrlEncodedContent(data));
    }

    /// <summary>Pulls the first link in a mail body that points at the given page path.</summary>
    public static string ExtractLink(string textBody, string pathFragment)
    {
        var match = Regex.Match(textBody, @"https://\S*" + Regex.Escape(pathFragment) + @"\S*");
        Assert.True(match.Success, $"No link containing {pathFragment} in mail body");
        return match.Value;
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex TokenRegex();
}
