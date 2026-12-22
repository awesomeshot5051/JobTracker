using JobTracker.Data;
using JobTracker.Data.Domain;
using Microsoft.EntityFrameworkCore;

namespace JobTracker.Application.Dashboard;

public sealed record RecentInteraction(Guid ApplicationId, string Company, InteractionType Type, string Summary, DateTimeOffset OccurredAt);

public sealed class DashboardData
{
    public int Total { get; init; }

    public int Active { get; init; }

    /// <summary>Every status in workflow order, with zero for the ones with no applications.</summary>
    public IReadOnlyList<KeyValuePair<ApplicationStatus, int>> StatusCounts { get; init; } = [];

    /// <summary>Open applications whose follow-up date is today or earlier, most overdue first.</summary>
    public IReadOnlyList<JobApplication> FollowUpsDue { get; init; } = [];

    /// <summary>Open applications with a follow-up in the next 7 days.</summary>
    public IReadOnlyList<JobApplication> FollowUpsSoon { get; init; } = [];

    public IReadOnlyList<RecentInteraction> RecentInteractions { get; init; } = [];

    public IReadOnlyList<JobApplication> RecentApplications { get; init; } = [];
}

/// <summary>Numbers and lists for the signed-in user's dashboard. Every query names the user, on top of the global filter.</summary>
public sealed class DashboardService(ApplicationDbContext db, ICurrentUser currentUser, TimeProvider clock)
{
    /// <summary>Statuses where nothing more is expected, so they never show up as needing a follow-up.</summary>
    public static readonly ApplicationStatus[] ClosedStatuses =
    [
        ApplicationStatus.Accepted, ApplicationStatus.Rejected, ApplicationStatus.Withdrawn, ApplicationStatus.Ghosted,
    ];

    private string UserId => currentUser.UserId ?? throw new InvalidOperationException("No signed-in user.");

    public async Task<DashboardData> GetAsync(CancellationToken cancellationToken = default)
    {
        var userId = UserId;
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var soon = today.AddDays(7);
        var closed = ClosedStatuses;

        var counts = await db.JobApplications.AsNoTracking()
            .Where(a => a.UserId == userId)
            .GroupBy(a => a.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);
        var byStatus = counts.ToDictionary(c => c.Status, c => c.Count);
        var ordered = Enum.GetValues<ApplicationStatus>().Select(s => new KeyValuePair<ApplicationStatus, int>(s, byStatus.GetValueOrDefault(s))).ToList();

        var due = await db.JobApplications.AsNoTracking()
            .Where(a => a.UserId == userId && a.FollowUpDate != null && a.FollowUpDate <= today && !closed.Contains(a.Status))
            .OrderBy(a => a.FollowUpDate).ThenBy(a => a.Id)
            .Take(10)
            .ToListAsync(cancellationToken);

        var upcoming = await db.JobApplications.AsNoTracking()
            .Where(a => a.UserId == userId && a.FollowUpDate != null && a.FollowUpDate > today && a.FollowUpDate <= soon && !closed.Contains(a.Status))
            .OrderBy(a => a.FollowUpDate).ThenBy(a => a.Id)
            .Take(10)
            .ToListAsync(cancellationToken);

        // Load whole entities (not a projection) so company and summary are decrypted as they are read.
        var recentInteractions = (await db.Interactions.AsNoTracking()
            .Include(i => i.JobApplication)
            .Where(i => i.UserId == userId)
            .OrderByDescending(i => i.OccurredAt).ThenBy(i => i.Id)
            .Take(8)
            .ToListAsync(cancellationToken))
            .Select(i => new RecentInteraction(i.JobApplicationId, i.JobApplication!.Company, i.Type, i.Summary, i.OccurredAt))
            .ToList();

        var recentApplications = await db.JobApplications.AsNoTracking()
            .Where(a => a.UserId == userId)
            .OrderByDescending(a => a.UpdatedAt).ThenBy(a => a.Id)
            .Take(5)
            .ToListAsync(cancellationToken);

        var total = ordered.Sum(kv => kv.Value);
        return new DashboardData
        {
            Total = total,
            Active = ordered.Where(kv => !closed.Contains(kv.Key)).Sum(kv => kv.Value),
            StatusCounts = ordered,
            FollowUpsDue = due,
            FollowUpsSoon = upcoming,
            RecentInteractions = recentInteractions,
            RecentApplications = recentApplications,
        };
    }
}
