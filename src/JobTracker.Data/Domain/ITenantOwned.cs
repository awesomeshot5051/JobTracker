namespace JobTracker.Data.Domain;

/// <summary>An entity that belongs to exactly one user. Every query and every write is scoped to that user.</summary>
public interface ITenantOwned
{
    string UserId { get; set; }
}
