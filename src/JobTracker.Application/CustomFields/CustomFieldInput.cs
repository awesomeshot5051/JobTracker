using System.ComponentModel.DataAnnotations;
using JobTracker.Application.Applications;
using JobTracker.Data.Domain;

namespace JobTracker.Application.CustomFields;

public sealed class CustomFieldInput : IValidatableObject
{
    [Required, StringLength(60)]
    public string Name { get; set; } = "";

    public CustomFieldType Type { get; set; } = CustomFieldType.Text;

    /// <summary>For Select fields: one choice per line.</summary>
    [StringLength(2000), Display(Name = "Choices (one per line)")]
    public string? Options { get; set; }

    public IEnumerable<string> OptionList() =>
        (Options ?? "")
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase);

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!Enum.IsDefined(Type))
        {
            yield return new ValidationResult("The field type is not valid.", [nameof(Type)]);
        }

        if (ApplicationCsv.IsReservedHeader(Name))
        {
            yield return new ValidationResult("That name is already used by a built-in field.", [nameof(Name)]);
        }

        if (Type == CustomFieldType.Select)
        {
            var options = OptionList().ToList();
            if (options.Count < 2)
            {
                yield return new ValidationResult("Add at least two choices, one per line.", [nameof(Options)]);
            }

            if (options.Count > CustomFieldValues.MaxOptions || options.Any(o => o.Length > CustomFieldValues.MaxOptionLength))
            {
                yield return new ValidationResult($"Use at most {CustomFieldValues.MaxOptions} choices of up to {CustomFieldValues.MaxOptionLength} characters.", [nameof(Options)]);
            }
        }
    }
}
