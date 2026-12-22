using JobTracker.Application.Applications;
using JobTracker.Application.Identity;
using JobTracker.Data;
using JobTracker.Data.Domain;
using JobTracker.Data.Extensions;
using JobTracker.Data.Identity;
using JobTracker.Data.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JobTracker.Tests.Infrastructure;

/// <summary>A stand-in for the signed-in user. Tests set UserId to act as different people.</summary>
public sealed class TestCurrentUser : ICurrentUser
{
    public string? UserId { get; set; }
}

/// <summary>Per-user data keys for tests that act directly on the services. A user without an entry has a locked vault.</summary>
public sealed class TestVaultKeys : IVaultKeyProvider
{
    public Dictionary<string, byte[]> Keys { get; } = new(StringComparer.Ordinal);

    public byte[]? GetKey(string userId) => Keys.TryGetValue(userId, out var key) ? (byte[])key.Clone() : null;
}

/// <summary>Real services on the real database, with a switchable "who is signed in".</summary>
public sealed class TenantHarness : IAsyncDisposable
{
    private readonly ServiceProvider _provider;

    public TestVaultKeys VaultKeys { get; } = new();

    public FakeBreachedPasswordChecker BreachedPasswords { get; } = new();

    public JobTracker.Application.Vault.VaultSessionStore Sessions => _provider.GetRequiredService<JobTracker.Application.Vault.VaultSessionStore>();

    public TenantHarness(string connectionString)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<Microsoft.Extensions.Configuration.IConfiguration>(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        services.AddJobTrackerData(connectionString);
        services.AddDataProtection();
        services.AddIdentityCore<ApplicationUser>().AddEntityFrameworkStores<ApplicationDbContext>();
        services.AddSingleton(VaultKeys);
        services.AddSingleton<IVaultKeyProvider>(VaultKeys);
        services.AddScoped<TestCurrentUser>();
        services.AddScoped<ICurrentUser>(sp => sp.GetRequiredService<TestCurrentUser>());
        services.AddJobTrackerApplications();
        // Argon2id at test cost, and no network for the breach check.
        services.Configure<JobTracker.Application.Options.Argon2Options>(o =>
        {
            o.MemoryKiB = 1024;
            o.Iterations = 1;
        });
        services.AddSingleton<JobTracker.Application.Security.IBreachedPasswordChecker>(BreachedPasswords);
        _provider = services.BuildServiceProvider();
    }

    /// <summary>Runs an action as the given user (null means nobody is signed in) in its own scope and context.</summary>
    public async Task<T> AsAsync<T>(string? userId, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = _provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TestCurrentUser>().UserId = userId;
        return await action(scope.ServiceProvider);
    }

    public Task AsAsync(string? userId, Func<IServiceProvider, Task> action) =>
        AsAsync<int>(userId, async sp =>
        {
            await action(sp);
            return 0;
        });

    /// <summary>Creates a user row (the foreign key target) with an unlocked vault key, and returns its id.</summary>
    public async Task<string> CreateUserAsync()
    {
        var id = Guid.NewGuid().ToString();
        VaultKeys.Keys[id] = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        await AsAsync(null, async sp =>
        {
            var db = sp.GetRequiredService<ApplicationDbContext>();
            db.Users.Add(new ApplicationUser { Id = id, UserName = id, NormalizedUserName = id.ToUpperInvariant(), Email = id + "@example.test", NormalizedEmail = id.ToUpperInvariant() + "@EXAMPLE.TEST" });
            await db.SaveChangesAsync();
        });
        return id;
    }

    /// <summary>Counts rows across all tenants, bypassing the filters. For assertions only.</summary>
    public async Task<(int Applications, int Contacts, int Interactions)> CountAllAsync(string? userId = null) =>
        await AsAsync(null, async sp =>
        {
            var db = sp.GetRequiredService<ApplicationDbContext>();
            var apps = db.JobApplications.IgnoreQueryFilters();
            var contacts = db.Contacts.IgnoreQueryFilters();
            var interactions = db.Interactions.IgnoreQueryFilters();
            if (userId is not null)
            {
                apps = apps.Where(a => a.UserId == userId);
                contacts = contacts.Where(c => c.UserId == userId);
                interactions = interactions.Where(i => i.UserId == userId);
            }

            return (await apps.CountAsync(), await contacts.CountAsync(), await interactions.CountAsync());
        });

    public static JobApplicationInput SampleApplication(string company = "Acme", string title = "Engineer") => new()
    {
        Company = company,
        JobTitle = title,
        Source = "LinkedIn",
        Location = "Austin, TX",
        Status = ApplicationStatus.Applied,
        DateApplied = new DateOnly(2026, 3, 14),
        FollowUpDate = new DateOnly(2026, 3, 28),
    };

    public async ValueTask DisposeAsync() => await _provider.DisposeAsync();
}
