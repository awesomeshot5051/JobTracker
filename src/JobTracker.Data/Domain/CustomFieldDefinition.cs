namespace JobTracker.Data.Domain;

public enum CustomFieldType
{
    Text,
    Number,
    Date,
    Checkbox,
    Select,
}

/// <summary>
/// A field one user added to their own applications (for example "Visa sponsorship" or "Hiring manager").
/// Definitions live in a shared table scoped by <see cref="ITenantOwned.UserId"/>. The values live in
/// <see cref="JobApplication.CustomFieldsJson"/>, keyed by this definition's id.
/// </summary>
public class CustomFieldDefinition : IEncryptedEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string UserId { get; set; } = "";

    public string Name { get; set; } = "";

    public CustomFieldType Type { get; set; } = CustomFieldType.Text;

    /// <summary>For <see cref="CustomFieldType.Select"/>: the allowed choices as a JSON array of strings.</summary>
    public string? OptionsJson { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
