using System.Text;

namespace JobTracker.Application.Csv;

public sealed class CsvFormatException(string message) : Exception(message);

/// <summary>Minimal RFC 4180 reader and writer, plus protection against spreadsheet formula injection.</summary>
public static class CsvFormat
{
    private static readonly char[] FormulaStarts = ['=', '+', '-', '@', '\t', '\r'];
    private static readonly System.Buffers.SearchValues<char> FormulaStartValues = System.Buffers.SearchValues.Create(FormulaStarts);
    private static readonly System.Buffers.SearchValues<char> QuoteTriggers = System.Buffers.SearchValues.Create([',', '"', '\r', '\n']);

    /// <summary>
    /// A cell that starts with = + - @ can run as a formula when the file is opened in Excel or Sheets. Exported
    /// cells that start that way get a leading apostrophe, which spreadsheets show as plain text. The importer
    /// removes that apostrophe again, so data round-trips unchanged.
    /// </summary>
    public static string Protect(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "";
        }

        return StartsWithTrigger(value) ? "'" + value : value;
    }

    /// <summary>
    /// Reverses <see cref="Protect"/>. The encoding is exact: a value is prefixed when it is zero or more apostrophes
    /// followed by a trigger character, and exactly one apostrophe is removed in that same case. Text like
    /// "it's" or "'quoted" is never touched, and "'@home" survives a round trip.
    /// </summary>
    public static string Unprotect(string value) =>
        value.Length >= 2 && value[0] == '\'' && StartsWithTrigger(value) ? value[1..] : value;

    private static bool StartsWithTrigger(string value)
    {
        var i = 0;
        while (i < value.Length && value[i] == '\'')
        {
            i++;
        }

        return i < value.Length && FormulaStartValues.Contains(value[i]);
    }

    public static string Write(IEnumerable<IReadOnlyList<string?>> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var builder = new StringBuilder();
        foreach (var row in rows)
        {
            for (var i = 0; i < row.Count; i++)
            {
                if (i > 0)
                {
                    builder.Append(',');
                }

                builder.Append(Quote(Protect(row[i])));
            }

            builder.Append("\r\n");
        }

        return builder.ToString();
    }

    private static string Quote(string value)
    {
        var needsQuotes = value.Length > 0
            && (value.AsSpan().IndexOfAny(QuoteTriggers) >= 0 || value[0] == ' ' || value[^1] == ' ');
        return needsQuotes ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
    }

    /// <summary>Parses CSV text into rows of cells. Accepts CRLF, LF, or CR line ends, quoted cells with embedded line breaks, and a leading byte order mark.</summary>
    public static List<List<string>> Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > 0 && text[0] == '\uFEFF')
        {
            text = text[1..];
        }

        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var inQuotes = false;
        var cellStarted = false;

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        cell.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    cell.Append(c);
                }

                continue;
            }

            switch (c)
            {
                case '"' when cell.Length == 0 && !cellStarted:
                    inQuotes = true;
                    cellStarted = true;
                    break;
                case '"':
                    throw new CsvFormatException($"A quote appears in the middle of a value near character {i + 1}. Wrap values that contain quotes in double quotes.");
                case ',':
                    row.Add(cell.ToString());
                    cell.Clear();
                    cellStarted = false;
                    break;
                case '\r':
                case '\n':
                    if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                    {
                        i++;
                    }

                    row.Add(cell.ToString());
                    cell.Clear();
                    cellStarted = false;
                    rows.Add(row);
                    row = [];
                    break;
                default:
                    cell.Append(c);
                    cellStarted = true;
                    break;
            }
        }

        if (inQuotes)
        {
            throw new CsvFormatException("A quoted value is never closed.");
        }

        if (cell.Length > 0 || cellStarted || row.Count > 0)
        {
            row.Add(cell.ToString());
            rows.Add(row);
        }

        return rows;
    }
}
