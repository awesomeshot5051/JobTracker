using System.ComponentModel.DataAnnotations;
using JobTracker.Data.Domain;

namespace JobTracker.Application.Applications;

public sealed class ContactInput : IValidatableObject
{
    [Required, StringLength(200)]
    public string Name { get; set; } = "";

    [StringLength(200)]
    public string? Role { get; set; }

    [EmailAddress, StringLength(254)]
    public string? Email { get; set; }

    [StringLength(50)]
    public string? Phone { get; set; }

    [StringLength(500), Display(Name = "LinkedIn URL")]
    public string? LinkedInUrl { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!string.IsNullOrWhiteSpace(LinkedInUrl) && !UrlRules.IsHttpUrl(LinkedInUrl))
        {
            yield return new ValidationResult("Enter a web address starting with http:// or https://.", [nameof(LinkedInUrl)]);
        }
    }

    public static ContactInput From(Contact c) => new()
    {
        Name = c.Name,
        Role = c.Role,
        Email = c.Email,
        Phone = c.Phone,
        LinkedInUrl = c.LinkedInUrl,
    };
}

public sealed class InteractionInput
{
    /// <summary>Date and time in UTC.</summary>
    [Required]
    public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow;

    public InteractionType Type { get; set; } = InteractionType.Note;

    [Required, StringLength(4000), Display(Name = "What happened")]
    public string Summary { get; set; } = "";
}
