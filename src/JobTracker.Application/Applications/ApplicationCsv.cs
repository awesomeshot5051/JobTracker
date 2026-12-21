using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text;
using JobTracker.Application.Csv;
using JobTracker.Application.CustomFields;
using JobTracker.Data.Domain;

namespace JobTracker.Application.Applications;

public sealed record CsvImportRow(int RowNumber, JobApplicationInput Input);

public sealed class CsvImportResult
{
    public List<CsvImportRow> Rows { get; } = [];

    /// <summary>Problems that stop the import. When there are any, nothing is imported.</summary>
    public List<string> Errors { get; } = [];

    public List<string> IgnoredColumns { get; } = [];
}

/// <summary>Converts job applications to and from CSV. The export is a valid import file.</summary>
public static class ApplicationCsv
{
    public const int MaxRows = 5000;
    public const int MaxBytes = 2 * 1024 * 1024;

    private static readonly string[] BuiltInHeaders =
    [
        "Company", "Job title", "Posting URL", "Source", "Location", "Employment type", "Work arrangement",
        "Pay from", "Pay to", "Pay period", "Currency", "Status", "Date applied", "Follow-up date", "Notes",
    ];

    // Header spellings accepted on import, by normalized key (letters and digits only, lowercase).
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.Ordinal)
    {
        ["company"] = "Company", ["employer"] = "Company", ["organization"] = "Company",
        ["jobtitle"] = "Job title", ["title"] = "Job title", ["position"] = "Job title", ["role"] = "Job title",
        ["postingurl"] = "Posting URL", ["url"] = "Posting URL", ["link"] = "Posting URL", ["posting"] = "Posting URL",
        ["source"] = "Source",
        ["location"] = "Location",
        ["employmenttype"] = "Employment type", ["type"] = "Employment type",
        ["workarrangement"] = "Work arrangement", ["arrangement"] = "Work arrangement",
        ["payfrom"] = "Pay from", ["paymin"] = "Pay from", ["minpay"] = "Pay from",
        ["payto"] = "Pay to", ["paymax"] = "Pay to", ["maxpay"] = "Pay to",
        ["payperiod"] = "Pay period",
        ["currency"] = "Currency", ["paycurrency"] = "Currency",
        ["status"] = "Status",
        ["dateapplied"] = "Date applied", ["applied"] = "Date applied", ["applieddate"] = "Date applied",
        ["followupdate"] = "Follow-up date", ["followup"] = "Follow-up date",
        ["notes"] = "Notes",
    };

    public static readonly string[] DateFormats = ["yyyy-MM-dd", "M/d/yyyy", "MM/dd/yyyy", "yyyy/M/d"];

    public static string Key(string header) => new(header.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>True when a custom field with this name would collide with a built-in column.</summary>
    public static bool IsReservedHeader(string name) => Aliases.ContainsKey(Key(name));

    public static string Export(IEnumerable<JobApplication> applications, IReadOnlyList<CustomFieldDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(applications);
        ArgumentNullException.ThrowIfNull(definitions);
        var rows = new List<IReadOnlyList<string?>> { BuiltInHeaders.Concat(definitions.Select(d => d.Name)).ToList() };
        foreach (var a in applications)
        {
            var values = CustomFieldValues.Parse(a.CustomFieldsJson);
            rows.Add(
            [
                a.Company, a.JobTitle, a.PostingUrl, a.Source, a.Location,
                a.EmploymentType.ToString(), a.WorkArrangement.ToString(),
                Number(a.PayMin), Number(a.PayMax), a.PayPeriod?.ToString(), a.PayCurrency,
                a.Status.ToString(), Date(a.DateApplied), Date(a.FollowUpDate), a.Notes,
                .. definitions.Select(d => values.TryGetValue(d.Id, out var v) ? v : null),
            ]);
        }

        return CsvFormat.Write(rows);
    }

    /// <summary>A header row and one example row, so a new user can see the format.</summary>
    public static string Template(IReadOnlyList<CustomFieldDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        var example = new List<string?>
        {
            "Example Corp", "Software Engineer", "https://example.com/jobs/123", "LinkedIn", "Austin, TX",
            "FullTime", "Hybrid", "90000", "120000", "Yearly", "USD", "Applied", "2026-03-14", "2026-03-28", "Phone screen next week",
        };
        example.AddRange(definitions.Select(_ => (string?)null));
        return CsvFormat.Write([BuiltInHeaders.Concat(definitions.Select(d => d.Name)).ToList(), example]);
    }

    public static CsvImportResult Parse(string text, IReadOnlyList<CustomFieldDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(definitions);
        var result = new CsvImportResult();

        List<List<string>> rows;
        try
        {
            rows = CsvFormat.Parse(text);
        }
        catch (CsvFormatException ex)
        {
            result.Errors.Add(ex.Message);
            return result;
        }

        if (rows.Count == 0)
        {
            result.Errors.Add("The file is empty.");
            return result;
        }

        if (rows.Count - 1 > MaxRows)
        {
            result.Errors.Add($"The file has more than {MaxRows} rows. Split it into smaller files.");
            return result;
        }

        var columns = MapColumns(rows[0], definitions, result);
        if (result.Errors.Count > 0)
        {
            return result;
        }

        for (var i = 1; i < rows.Count; i++)
        {
            var cells = rows[i];
            if (cells.All(string.IsNullOrWhiteSpace))
            {
                continue;
            }

            var rowNumber = i + 1;
            var problems = new List<string>();
            var input = BuildInput(cells, columns, definitions, problems);
            if (problems.Count == 0)
            {
                Validate(input, definitions, problems);
            }

            if (problems.Count == 0)
            {
                result.Rows.Add(new CsvImportRow(rowNumber, input));
            }
            else
            {
                result.Errors.AddRange(problems.Select(p => $"Row {rowNumber}: {p}"));
            }
        }

        if (result.Rows.Count == 0 && result.Errors.Count == 0)
        {
            result.Errors.Add("The file has a header but no data rows.");
        }

        return result;
    }

    private sealed record Columns(Dictionary<string, int> BuiltIn, Dictionary<Guid, int> Custom);

    private static Columns MapColumns(List<string> header, IReadOnlyList<CustomFieldDefinition> definitions, CsvImportResult result)
    {
        var builtIn = new Dictionary<string, int>(StringComparer.Ordinal);
        var custom = new Dictionary<Guid, int>();
        for (var i = 0; i < header.Count; i++)
        {
            var name = CsvFormat.Unprotect(header[i]).Trim();
            if (name.Length == 0)
            {
                continue;
            }

            if (Aliases.TryGetValue(Key(name), out var canonical))
            {
                if (!builtIn.TryAdd(canonical, i))
                {
                    result.Errors.Add($"The column \"{canonical}\" appears more than once.");
                }

                continue;
            }

            var definition = definitions.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase));
            if (definition is not null && custom.TryAdd(definition.Id, i))
            {
                continue;
            }

            result.IgnoredColumns.Add(name);
        }

        if (!builtIn.ContainsKey("Company") || !builtIn.ContainsKey("Job title"))
        {
            result.Errors.Add("The first row must be a header with at least the columns \"Company\" and \"Job title\".");
        }

        return new Columns(builtIn, custom);
    }

    private static JobApplicationInput BuildInput(List<string> cells, Columns columns, IReadOnlyList<CustomFieldDefinition> definitions, List<string> problems)
    {
        string? Cell(string header) =>
            columns.BuiltIn.TryGetValue(header, out var index) && index < cells.Count
                ? CsvFormat.Unprotect(cells[index]).Trim() is { Length: > 0 } v ? v : null
                : null;

        var input = new JobApplicationInput
        {
            Company = Cell("Company") ?? "",
            JobTitle = Cell("Job title") ?? "",
            PostingUrl = Cell("Posting URL"),
            Source = Cell("Source"),
            Location = Cell("Location"),
            PayCurrency = Cell("Currency"),
            Notes = Cell("Notes"),
        };

        if (Cell("Employment type") is { } employment)
        {
            input.EmploymentType = Key(employment) switch
            {
                "fulltime" or "ft" or "full" => EmploymentType.FullTime,
                "parttime" or "pt" or "part" => EmploymentType.PartTime,
                _ => Bad(problems, $"Employment type \"{employment}\" is not Full-time or Part-time.", input.EmploymentType),
            };
        }

        if (Cell("Work arrangement") is { } arrangement)
        {
            input.WorkArrangement = Key(arrangement) switch
            {
                "remote" => WorkArrangement.Remote,
                "hybrid" => WorkArrangement.Hybrid,
                "onsite" or "office" or "inoffice" or "inperson" => WorkArrangement.OnSite,
                _ => Bad(problems, $"Work arrangement \"{arrangement}\" is not Remote, Hybrid, or On-site.", input.WorkArrangement),
            };
        }

        if (Cell("Status") is { } status)
        {
            var match = Enum.GetValues<ApplicationStatus>().Cast<ApplicationStatus?>().FirstOrDefault(s => Key(s!.Value.ToString()) == Key(status));
            input.Status = match ?? Bad(problems, $"Status \"{status}\" is not one of: {string.Join(", ", Enum.GetNames<ApplicationStatus>())}.", input.Status);
        }

        if (Cell("Pay period") is { } period)
        {
            input.PayPeriod = Key(period) switch
            {
                "hourly" or "hour" or "perhour" or "hr" => PayPeriod.Hourly,
                "yearly" or "year" or "peryear" or "annual" or "annually" or "salary" => PayPeriod.Yearly,
                _ => Bad<PayPeriod?>(problems, $"Pay period \"{period}\" is not Hourly or Yearly.", null),
            };
        }

        input.PayMin = ParseMoney(Cell("Pay from"), "Pay from", problems);
        input.PayMax = ParseMoney(Cell("Pay to"), "Pay to", problems);
        input.DateApplied = ParseDate(Cell("Date applied"), "Date applied", problems);
        input.FollowUpDate = ParseDate(Cell("Follow-up date"), "Follow-up date", problems);

        foreach (var (id, index) in columns.Custom)
        {
            if (index < cells.Count && CsvFormat.Unprotect(cells[index]).Trim() is { Length: > 0 } value)
            {
                input.CustomFields[id] = value;
            }
        }

        if (problems.Count == 0)
        {
            try
            {
                var normalized = CustomFieldValues.Normalize(definitions.ToList(), input.CustomFields);
                input.CustomFields = normalized.ToDictionary(kv => kv.Key, kv => (string?)kv.Value);
            }
            catch (ValidationException ex)
            {
                problems.Add(ex.Message);
            }
        }

        return input;
    }

    private static void Validate(JobApplicationInput input, IReadOnlyList<CustomFieldDefinition> definitions, List<string> problems)
    {
        _ = definitions;
        var results = new List<ValidationResult>();
        if (!Validator.TryValidateObject(input, new ValidationContext(input), results, validateAllProperties: true))
        {
            problems.AddRange(results.Select(r => r.ErrorMessage ?? "Invalid value."));
        }
    }

    private static T Bad<T>(List<string> problems, string message, T fallback)
    {
        problems.Add(message);
        return fallback;
    }

    private static decimal? ParseMoney(string? value, string column, List<string> problems)
    {
        if (value is null)
        {
            return null;
        }

        var cleaned = value.Replace("$", string.Empty, StringComparison.Ordinal).Replace(",", string.Empty, StringComparison.Ordinal).Trim();
        if (decimal.TryParse(cleaned, NumberStyles.Number, CultureInfo.InvariantCulture, out var number))
        {
            return number;
        }

        problems.Add($"{column} \"{value}\" is not a number.");
        return null;
    }

    private static DateOnly? ParseDate(string? value, string column, List<string> problems)
    {
        if (value is null)
        {
            return null;
        }

        if (DateOnly.TryParseExact(value, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return date;
        }

        problems.Add($"{column} \"{value}\" is not a date. Use 2026-03-14 or 3/14/2026.");
        return null;
    }

    private static string? Number(decimal? value) => value?.ToString("0.##", CultureInfo.InvariantCulture);

    private static string? Date(DateOnly? value) => value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The file bytes for a download: UTF-8 with a byte order mark so Excel reads accents correctly.</summary>
    public static byte[] ToFileBytes(string csv) => Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray();
}
