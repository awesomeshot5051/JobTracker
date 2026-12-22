namespace JobTracker.Data.Domain;

public class Contact : IEncryptedEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string UserId { get; set; } = "";

    public Guid JobApplicationId { get; set; }

    public JobApplication? JobApplication { get; set; }

    public string Name { get; set; } = "";

    public string? Role { get; set; }

    public string? Email { get; set; }

    public string? Phone { get; set; }

    public string? LinkedInUrl { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
