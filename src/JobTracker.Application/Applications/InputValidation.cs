using System.ComponentModel.DataAnnotations;

namespace JobTracker.Application.Applications;

internal static class InputValidation
{
    /// <summary>Runs the same attribute and IValidatableObject rules the pages use, so the services stay safe when called from anywhere.</summary>
    public static void EnsureValid(object input)
    {
        var results = new List<ValidationResult>();
        if (!Validator.TryValidateObject(input, new ValidationContext(input), results, validateAllProperties: true))
        {
            throw new ValidationException(string.Join(" ", results.Select(r => r.ErrorMessage)));
        }
    }

    public static string? Clean(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }
}
