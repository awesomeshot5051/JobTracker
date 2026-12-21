namespace JobTracker.Data;

/// <summary>
/// The signed-in user for the current request. The DbContext uses it to scope every tenant-owned query.
/// A null UserId (nobody signed in, background work) means "no tenant": such a context sees no tenant data.
/// </summary>
public interface ICurrentUser
{
    string? UserId { get; }
}
