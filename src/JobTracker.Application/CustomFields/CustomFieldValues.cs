using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json;
using JobTracker.Data.Domain;

namespace JobTracker.Application.CustomFields;

/// <summary>
/// Reads, validates, and writes the per-application custom field values. Values are stored as text keyed by the
/// definition id, and every value is checked against its definition's type before it is saved.
/// </summary>
public static class CustomFieldValues
{
    public const int MaxTextLength = 500;
    public const int MaxOptions = 25;
    public const int MaxOptionLength = 60;

    private static readonly JsonSerializerOptions Json = new();

    public static Dictionary<Guid, string> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            var raw = JsonSerializer.Deserialize<Dictionary<string, string?>>(json, Json) ?? [];
            return raw
                .Where(kv => Guid.TryParse(kv.Key, out _) && !string.IsNullOrEmpty(kv.Value))
                .ToDictionary(kv => Guid.Parse(kv.Key), kv => kv.Value!);
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static string? Serialize(IReadOnlyDictionary<Guid, string> values) =>
        values.Count == 0
            ? null
            : JsonSerializer.Serialize(values.ToDictionary(kv => kv.Key.ToString(), kv => kv.Value), Json);

    public static IReadOnlyList<string> ParseOptions(string? optionsJson)
    {
        if (string.IsNullOrWhiteSpace(optionsJson))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<string>>(optionsJson, Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static string SerializeOptions(IEnumerable<string> options) => JsonSerializer.Serialize(options.ToList(), Json);

    /// <summary>
    /// Checks submitted values against the user's own definitions and returns the cleaned set (blank values are
    /// dropped). A value for an id that is not one of this user's definitions is an error, never silently stored.
    /// </summary>
    public static Dictionary<Guid, string> Normalize(
        IReadOnlyCollection<CustomFieldDefinition> definitions,
        IDictionary<Guid, string?>? submitted,
        IReadOnlyDictionary<Guid, string>? existing = null)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        var result = new Dictionary<Guid, string>();
        if (submitted is null)
        {
            return result;
        }

        var byId = definitions.ToDictionary(d => d.Id);
        foreach (var (id, raw) in submitted)
        {
            if (!byId.TryGetValue(id, out var definition))
            {
                throw new ValidationException("A custom field in the form does not exist.");
            }

            var value = raw?.Trim();
            if (string.IsNullOrEmpty(value))
            {
                continue;
            }

            // A Select value that is no longer one of the choices (the choice was renamed or removed) may stay as it is
            // until the user picks something else. Otherwise an unrelated edit of the application would be blocked.
            string? stored = null;
            var unchangedStale = definition.Type == CustomFieldType.Select
                && existing is not null
                && existing.TryGetValue(id, out stored)
                && string.Equals(stored, value, StringComparison.OrdinalIgnoreCase);
            result[id] = unchangedStale ? stored! : NormalizeValue(definition, value);
        }

        return result;
    }

    private static string NormalizeValue(CustomFieldDefinition definition, string value)
    {
        switch (definition.Type)
        {
            case CustomFieldType.Text:
                if (value.Length > MaxTextLength)
                {
                    throw new ValidationException($"{definition.Name} can be at most {MaxTextLength} characters.");
                }

                return value;

            case CustomFieldType.Number:
                var cleaned = value.Replace(",", string.Empty, StringComparison.Ordinal);
                if (!decimal.TryParse(cleaned, NumberStyles.Number | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var number) || Math.Abs(number) > 1_000_000_000_000_000m)
                {
                    throw new ValidationException($"{definition.Name} must be a number.");
                }

                return number.ToString(CultureInfo.InvariantCulture);

            case CustomFieldType.Date:
                if (!DateOnly.TryParseExact(value, JobTracker.Application.Applications.ApplicationCsv.DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                {
                    throw new ValidationException($"{definition.Name} must be a date like 2026-03-14 or 3/14/2026.");
                }

                return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            case CustomFieldType.Checkbox:
                if (!bool.TryParse(value, out var flag))
                {
                    throw new ValidationException($"{definition.Name} must be yes or no.");
                }

                return flag ? "true" : "false";

            case CustomFieldType.Select:
                var options = ParseOptions(definition.OptionsJson);
                var match = options.FirstOrDefault(o => string.Equals(o, value, StringComparison.OrdinalIgnoreCase));
                return match ?? throw new ValidationException($"{definition.Name} must be one of the listed choices.");

            default:
                throw new ValidationException($"{definition.Name} has an unknown type.");
        }
    }

    /// <summary>Text to show for a stored value.</summary>
    public static string Display(CustomFieldDefinition definition, string value) => definition.Type switch
    {
        CustomFieldType.Checkbox => value == "true" ? "Yes" : "No",
        _ => value,
    };
}
