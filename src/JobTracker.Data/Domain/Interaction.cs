namespace JobTracker.Data.Domain;

public class Interaction : IEncryptedEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string UserId { get; set; } = "";

    public Guid JobApplicationId { get; set; }

    public JobApplication? JobApplication { get; set; }

    /// <summary>When it happened (UTC).</summary>
    public DateTimeOffset OccurredAt { get; set; }

    public InteractionType Type { get; set; } = InteractionType.Note;

    public string Summary { get; set; } = "";

    public DateTimeOffset CreatedAt { get; set; }
}
