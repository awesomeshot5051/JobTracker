using System.Linq.Expressions;
using JobTracker.Application.CustomFields;
using JobTracker.Data;
using JobTracker.Data.Domain;
using Microsoft.EntityFrameworkCore;

namespace JobTracker.Application.Applications;

/// <summary>
/// Job application CRUD for the signed-in user. Isolation does not rely on any one mechanism: the DbContext's
/// global query filter scopes every read, every query here also names the user explicitly, and the DbContext
/// refuses to save another user's rows. Methods return null or false for "not found" and for "not yours" alike,
/// so a guessed id reveals nothing.
/// </summary>
public sealed class JobApplicationService(ApplicationDbContext db, ICurrentUser currentUser, TimeProvider clock)
{
    public const int BoardLimit = 300;

    private string UserId => currentUser.UserId ?? throw new InvalidOperationException("No signed-in user.");

    public async Task<PagedResult<JobApplication>> ListAsync(JobApplicationQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var userId = UserId;
        var pageSize = Math.Clamp(query.PageSize, 1, JobApplicationQuery.MaxPageSize);
        var page = Math.Max(1, query.Page);

        var items = db.JobApplications.AsNoTracking().Where(a => a.UserId == userId);

        if (query.Status is { } status)
        {
            items = items.Where(a => a.Status == status);
        }

        if (query.EmploymentType is { } type)
        {
            items = items.Where(a => a.EmploymentType == type);
        }

        if (query.WorkArrangement is { } arrangement)
        {
            items = items.Where(a => a.WorkArrangement == arrangement);
        }

        // Company, title, location and source are encrypted, so the database can neither search nor sort by them.
        // When the request needs that, load the user's matching rows (decrypted as they load) and do it here. One
        // user has hundreds of applications, not millions, so this is cheap. Everything else is still paged in SQL.
        var terms = SearchTerms(query.Search).ToList();
        if (terms.Count > 0 || query.Sort is ApplicationSort.Company or ApplicationSort.Title)
        {
            var all = await items.ToListAsync(cancellationToken);
            var matching = all.Where(a => terms.All(term => Matches(a, term))).ToList();
            var ordered = OrderInMemory(matching, query.Sort, query.Descending);
            return new PagedResult<JobApplication>(ordered.Skip((page - 1) * pageSize).Take(pageSize).ToList(), matching.Count, page, pageSize);
        }

        var total = await items.CountAsync(cancellationToken);
        var pageItems = await Order(items, query.Sort, query.Descending).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        return new PagedResult<JobApplication>(pageItems, total, page, pageSize);
    }

    /// <summary>Loads one application with its contacts and interaction timeline (newest first).</summary>
    public async Task<JobApplication?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var userId = UserId;
        var application = await db.JobApplications
            .AsNoTracking()
            .AsSplitQuery()
            .Include(a => a.Contacts)
            .Include(a => a.Interactions.OrderByDescending(i => i.OccurredAt))
            .SingleOrDefaultAsync(a => a.Id == id && a.UserId == userId, cancellationToken);
        // Contact names are encrypted, so they are ordered here rather than in SQL.
        application?.Contacts.Sort((x, y) => TextOrder.Compare(x.Name, y.Name));
        return application;
    }

    public async Task<JobApplication> CreateAsync(JobApplicationInput input, CancellationToken cancellationToken = default)
    {
        InputValidation.EnsureValid(input);
        var now = clock.GetUtcNow();
        var definitions = await LoadDefinitionsAsync(cancellationToken);
        var application = new JobApplication { UserId = UserId, CreatedAt = now, UpdatedAt = now, StatusChangedAt = now };
        Apply(application, input, definitions);
        EnsureAppliedDate(application, now);
        db.JobApplications.Add(application);
        await db.SaveChangesAsync(cancellationToken);
        return application;
    }

    /// <summary>
    /// Imports many applications at once, all or nothing. Rows are checked first, so one bad row saves nothing.
    /// </summary>
    public async Task<int> ImportAsync(IReadOnlyList<JobApplicationInput> inputs, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (inputs.Count > ApplicationCsv.MaxRows)
        {
            throw new System.ComponentModel.DataAnnotations.ValidationException($"At most {ApplicationCsv.MaxRows} applications can be imported at once.");
        }

        var definitions = await LoadDefinitionsAsync(cancellationToken);
        var userId = UserId;
        var now = clock.GetUtcNow();
        var created = new List<JobApplication>(inputs.Count);
        foreach (var input in inputs)
        {
            InputValidation.EnsureValid(input);
            var application = new JobApplication { UserId = userId, CreatedAt = now, UpdatedAt = now, StatusChangedAt = now };
            Apply(application, input, definitions);
            EnsureAppliedDate(application, now);
            created.Add(application);
        }

        db.JobApplications.AddRange(created);
        await db.SaveChangesAsync(cancellationToken);
        return created.Count;
    }

    /// <summary>The most recently updated applications for the board view, newest first. Capped so the page stays light.</summary>
    public async Task<IReadOnlyList<JobApplication>> ListForBoardAsync(int limit = BoardLimit, CancellationToken cancellationToken = default)
    {
        var userId = UserId;
        return await db.JobApplications.AsNoTracking()
            .Where(a => a.UserId == userId)
            .OrderByDescending(a => a.UpdatedAt).ThenBy(a => a.Id)
            .Take(Math.Clamp(limit, 1, BoardLimit))
            .ToListAsync(cancellationToken);
    }

    /// <summary>Every application of the signed-in user, oldest first. For exports.</summary>
    public async Task<IReadOnlyList<JobApplication>> ListAllAsync(CancellationToken cancellationToken = default)
    {
        var userId = UserId;
        return await db.JobApplications.AsNoTracking()
            .Where(a => a.UserId == userId)
            .OrderBy(a => a.CreatedAt).ThenBy(a => a.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task<bool> UpdateAsync(Guid id, JobApplicationInput input, CancellationToken cancellationToken = default)
    {
        InputValidation.EnsureValid(input);
        var application = await FindTrackedAsync(id, cancellationToken);
        if (application is null)
        {
            return false;
        }

        var statusChanged = application.Status != input.Status;
        Apply(application, input, await LoadDefinitionsAsync(cancellationToken));
        var now = clock.GetUtcNow();
        EnsureAppliedDate(application, now);
        application.UpdatedAt = now;
        if (statusChanged)
        {
            application.StatusChangedAt = now;
        }

        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<bool> ChangeStatusAsync(Guid id, ApplicationStatus status, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(status))
        {
            throw new ArgumentOutOfRangeException(nameof(status));
        }

        var application = await FindTrackedAsync(id, cancellationToken);
        if (application is null)
        {
            return false;
        }

        if (application.Status != status)
        {
            var now = clock.GetUtcNow();
            application.Status = status;
            application.StatusChangedAt = now;
            application.UpdatedAt = now;
            EnsureAppliedDate(application, now);
            await db.SaveChangesAsync(cancellationToken);
        }

        return true;
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var application = await FindTrackedAsync(id, cancellationToken);
        if (application is null)
        {
            return false;
        }

        db.JobApplications.Remove(application);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>An application marked Applied with no date gets today's date, the same way from every path.</summary>
    private static void EnsureAppliedDate(JobApplication application, DateTimeOffset now)
    {
        if (application.Status == ApplicationStatus.Applied && application.DateApplied is null)
        {
            application.DateApplied = DateOnly.FromDateTime(now.UtcDateTime);
        }
    }

    private Task<JobApplication?> FindTrackedAsync(Guid id, CancellationToken cancellationToken)
    {
        var userId = UserId;
        return db.JobApplications.SingleOrDefaultAsync(a => a.Id == id && a.UserId == userId, cancellationToken);
    }

    private async Task<List<CustomFieldDefinition>> LoadDefinitionsAsync(CancellationToken cancellationToken)
    {
        var userId = UserId;
        return await db.CustomFieldDefinitions.AsNoTracking().Where(d => d.UserId == userId).ToListAsync(cancellationToken);
    }

    private static void Apply(JobApplication target, JobApplicationInput input, IReadOnlyCollection<CustomFieldDefinition> definitions)
    {
        if (!Enum.IsDefined(input.Status) || !Enum.IsDefined(input.EmploymentType) || !Enum.IsDefined(input.WorkArrangement)
            || (input.PayPeriod is { } period && !Enum.IsDefined(period)))
        {
            throw new System.ComponentModel.DataAnnotations.ValidationException("An option is not valid.");
        }

        target.Company = input.Company.Trim();
        target.JobTitle = input.JobTitle.Trim();
        target.PostingUrl = InputValidation.Clean(input.PostingUrl);
        target.Source = InputValidation.Clean(input.Source);
        target.Location = InputValidation.Clean(input.Location);
        target.EmploymentType = input.EmploymentType;
        target.WorkArrangement = input.WorkArrangement;
        target.PayMin = input.PayMin;
        target.PayMax = input.PayMax;
        target.PayPeriod = input.PayMin is null && input.PayMax is null ? null : input.PayPeriod;
        target.PayCurrency = input.PayMin is null && input.PayMax is null ? null : InputValidation.Clean(input.PayCurrency)?.ToUpperInvariant() ?? "USD";
        target.Status = input.Status;
        target.DateApplied = input.DateApplied;
        target.FollowUpDate = input.FollowUpDate;
        target.Notes = InputValidation.Clean(input.Notes);
        // Fields the form did not mention keep their stored values. A field is cleared by submitting it blank.
        var existing = CustomFieldValues.Parse(target.CustomFieldsJson);
        var submitted = CustomFieldValues.Normalize(definitions, input.CustomFields, existing);
        var known = definitions.Select(d => d.Id).ToHashSet();
        var merged = existing
            .Where(kv => known.Contains(kv.Key) && !input.CustomFields.ContainsKey(kv.Key))
            .ToDictionary(kv => kv.Key, kv => kv.Value);
        foreach (var (id, value) in submitted)
        {
            merged[id] = value;
        }

        target.CustomFieldsJson = CustomFieldValues.Serialize(merged);
    }

    /// <summary>The workflow position of a status, as an expression EF can turn into a SQL CASE.</summary>
    private static readonly Expression<Func<JobApplication, int>> StatusRank = a =>
        a.Status == ApplicationStatus.Saved ? 0
        : a.Status == ApplicationStatus.Applied ? 1
        : a.Status == ApplicationStatus.Screening ? 2
        : a.Status == ApplicationStatus.Interviewing ? 3
        : a.Status == ApplicationStatus.Offer ? 4
        : a.Status == ApplicationStatus.Accepted ? 5
        : a.Status == ApplicationStatus.Rejected ? 6
        : a.Status == ApplicationStatus.Withdrawn ? 7
        : 8;

    /// <summary>Case-insensitive and accent-insensitive, like the database collation the search used before the fields were encrypted.</summary>
    private static bool Matches(JobApplication a, string term) =>
        TextOrder.Contains(a.Company, term)
        || TextOrder.Contains(a.JobTitle, term)
        || TextOrder.Contains(a.Location, term)
        || TextOrder.Contains(a.Source, term);

    private static IEnumerable<string> SearchTerms(string? search) =>
        (search ?? "")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => t.Length > 100 ? t[..100] : t)
            .Take(5);

    private static IOrderedQueryable<JobApplication> Order(IQueryable<JobApplication> items, ApplicationSort sort, bool descending) => (sort, descending) switch
    {
        (ApplicationSort.Company, false) => items.OrderBy(a => a.Company).ThenBy(a => a.Id),
        (ApplicationSort.Company, true) => items.OrderByDescending(a => a.Company).ThenBy(a => a.Id),
        (ApplicationSort.Title, false) => items.OrderBy(a => a.JobTitle).ThenBy(a => a.Id),
        (ApplicationSort.Title, true) => items.OrderByDescending(a => a.JobTitle).ThenBy(a => a.Id),
        // Status is stored by name, so sort by workflow position instead of alphabetically.
        (ApplicationSort.Status, false) => items.OrderBy(StatusRank).ThenBy(a => a.Id),
        (ApplicationSort.Status, true) => items.OrderByDescending(StatusRank).ThenBy(a => a.Id),
        // Applications that were never applied to (no date) always come last.
        (ApplicationSort.DateApplied, false) => items.OrderBy(a => a.DateApplied == null).ThenBy(a => a.DateApplied).ThenBy(a => a.Id),
        (ApplicationSort.DateApplied, true) => items.OrderBy(a => a.DateApplied == null).ThenByDescending(a => a.DateApplied).ThenBy(a => a.Id),
        (ApplicationSort.FollowUp, false) => items.OrderBy(a => a.FollowUpDate == null).ThenBy(a => a.FollowUpDate).ThenBy(a => a.Id),
        (ApplicationSort.FollowUp, true) => items.OrderBy(a => a.FollowUpDate == null).ThenByDescending(a => a.FollowUpDate).ThenBy(a => a.Id),
        (_, false) => items.OrderBy(a => a.UpdatedAt).ThenBy(a => a.Id),
        _ => items.OrderByDescending(a => a.UpdatedAt).ThenBy(a => a.Id),
    };

    private static List<JobApplication> OrderInMemory(List<JobApplication> items, ApplicationSort sort, bool descending)
    {
        IOrderedEnumerable<JobApplication> ordered = (sort, descending) switch
        {
            (ApplicationSort.Company, false) => items.OrderBy(a => a.Company, TextOrder.Comparer),
            (ApplicationSort.Company, true) => items.OrderByDescending(a => a.Company, TextOrder.Comparer),
            (ApplicationSort.Title, false) => items.OrderBy(a => a.JobTitle, TextOrder.Comparer),
            (ApplicationSort.Title, true) => items.OrderByDescending(a => a.JobTitle, TextOrder.Comparer),
            (ApplicationSort.Status, false) => items.OrderBy(a => StatusRankOf(a.Status)),
            (ApplicationSort.Status, true) => items.OrderByDescending(a => StatusRankOf(a.Status)),
            (ApplicationSort.DateApplied, false) => items.OrderBy(a => a.DateApplied == null).ThenBy(a => a.DateApplied),
            (ApplicationSort.DateApplied, true) => items.OrderBy(a => a.DateApplied == null).ThenByDescending(a => a.DateApplied),
            (ApplicationSort.FollowUp, false) => items.OrderBy(a => a.FollowUpDate == null).ThenBy(a => a.FollowUpDate),
            (ApplicationSort.FollowUp, true) => items.OrderBy(a => a.FollowUpDate == null).ThenByDescending(a => a.FollowUpDate),
            (_, false) => items.OrderBy(a => a.UpdatedAt),
            _ => items.OrderByDescending(a => a.UpdatedAt),
        };
        return ordered.ThenBy(a => a.Id).ToList();
    }

    private static readonly Func<JobApplication, int> StatusRankCompiled = StatusRank.Compile();

    private static int StatusRankOf(ApplicationStatus status) => StatusRankCompiled(new JobApplication { Status = status });
}
