using System.Globalization;

namespace JobTracker.Application.Applications;

/// <summary>
/// How text is compared when it has to happen in the application instead of in SQL (encrypted columns cannot be
/// searched or sorted by the database): ignoring case and accents, like the database collation used before.
/// </summary>
public static class TextOrder
{
    public static readonly StringComparer Comparer = StringComparer.Create(CultureInfo.InvariantCulture, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace);

    private const CompareOptions Options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;

    public static int Compare(string? x, string? y) => Comparer.Compare(x, y);

    public static bool Contains(string? text, string term) =>
        text is not null && CultureInfo.InvariantCulture.CompareInfo.IndexOf(text, term, Options) >= 0;

    public static bool Equal(string? x, string? y) => Comparer.Equals(x, y);
}
