using JobTracker.Data.Domain;

namespace JobTracker.Application.Applications;

public enum ApplicationSort
{
    Updated,
    Company,
    Title,
    Status,
    DateApplied,
    FollowUp,
}

public sealed class JobApplicationQuery
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;

    public string? Search { get; set; }

    public ApplicationStatus? Status { get; set; }

    public EmploymentType? EmploymentType { get; set; }

    public WorkArrangement? WorkArrangement { get; set; }

    public ApplicationSort Sort { get; set; } = ApplicationSort.Updated;

    public bool Descending { get; set; } = true;

    public int Page { get; set; } = 1;

    public int PageSize { get; set; } = DefaultPageSize;
}

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize)
{
    public int TotalPages => Math.Max(1, (int)Math.Ceiling(Total / (double)PageSize));
}
