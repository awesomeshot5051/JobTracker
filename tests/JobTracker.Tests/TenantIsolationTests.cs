using System.ComponentModel.DataAnnotations;
using JobTracker.Application.Applications;
using JobTracker.Data;
using JobTracker.Data.Domain;
using JobTracker.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JobTracker.Tests;

/// <summary>
/// The tenant isolation guarantee, proven against a real database: user A's applications, contacts and
/// interactions are unreachable to user B by listing, by guessing ids, through the services, and through the
/// DbContext itself.
/// </summary>
[Collection(MariaDbCollection.Name)]
public sealed class TenantIsolationTests(MariaDbFixture db) : IAsyncLifetime
{
    private TenantHarness _h = null!;
    private string _a = "";
    private string _b = "";
    private Guid _appA;
    private Guid _contactA;
    private Guid _interactionA;

    public async Task InitializeAsync()
    {
        _h = new TenantHarness(db.ConnectionString);
        _a = await _h.CreateUserAsync();
        _b = await _h.CreateUserAsync();

        // User A owns one application with a contact and an interaction.
        _appA = (await _h.AsAsync(_a, sp => sp.GetRequiredService<JobApplicationService>().CreateAsync(TenantHarness.SampleApplication("A Corp", "A Role")))).Id;
        _contactA = (await _h.AsAsync(_a, sp => sp.GetRequiredService<ContactService>().AddAsync(_appA, new ContactInput { Name = "Alice Recruiter", Email = "alice@a.test" })))!.Id;
        _interactionA = (await _h.AsAsync(_a, sp => sp.GetRequiredService<InteractionService>().AddAsync(_appA, new InteractionInput { Type = InteractionType.Call, Summary = "Phone screen" })))!.Id;
    }

    public async Task DisposeAsync() => await _h.DisposeAsync();

    [Fact]
    public async Task Each_user_lists_only_their_own_applications()
    {
        await _h.AsAsync(_b, sp => sp.GetRequiredService<JobApplicationService>().CreateAsync(TenantHarness.SampleApplication("B Corp", "B Role")));

        var forA = await _h.AsAsync(_a, sp => sp.GetRequiredService<JobApplicationService>().ListAsync(new JobApplicationQuery()));
        var forB = await _h.AsAsync(_b, sp => sp.GetRequiredService<JobApplicationService>().ListAsync(new JobApplicationQuery()));

        Assert.Equal(["A Corp"], forA.Items.Select(a => a.Company).ToArray());
        Assert.Equal(["B Corp"], forB.Items.Select(a => a.Company).ToArray());
        Assert.Equal(1, forA.Total);
    }

    [Fact]
    public async Task Search_never_crosses_users()
    {
        var found = await _h.AsAsync(_b, sp => sp.GetRequiredService<JobApplicationService>().ListAsync(new JobApplicationQuery { Search = "A Corp" }));
        Assert.Empty(found.Items);
    }

    [Fact]
    public async Task A_guessed_application_id_reveals_nothing_and_changes_nothing()
    {
        Assert.Null(await _h.AsAsync(_b, sp => sp.GetRequiredService<JobApplicationService>().GetAsync(_appA)));
        Assert.False(await _h.AsAsync(_b, sp => sp.GetRequiredService<JobApplicationService>().UpdateAsync(_appA, TenantHarness.SampleApplication("Hijacked", "Hijacked"))));
        Assert.False(await _h.AsAsync(_b, sp => sp.GetRequiredService<JobApplicationService>().ChangeStatusAsync(_appA, ApplicationStatus.Rejected)));
        Assert.False(await _h.AsAsync(_b, sp => sp.GetRequiredService<JobApplicationService>().DeleteAsync(_appA)));

        var mine = await _h.AsAsync(_a, sp => sp.GetRequiredService<JobApplicationService>().GetAsync(_appA));
        Assert.NotNull(mine);
        Assert.Equal("A Corp", mine.Company);
        Assert.Equal(ApplicationStatus.Applied, mine.Status);
        Assert.Single(mine.Contacts);
        Assert.Single(mine.Interactions);
    }

    [Fact]
    public async Task Another_user_cannot_add_contacts_or_interactions_to_my_application()
    {
        Assert.Null(await _h.AsAsync(_b, sp => sp.GetRequiredService<ContactService>().AddAsync(_appA, new ContactInput { Name = "Intruder" })));
        Assert.Null(await _h.AsAsync(_b, sp => sp.GetRequiredService<InteractionService>().AddAsync(_appA, new InteractionInput { Summary = "Intruder" })));

        Assert.Equal((1, 1, 1), await _h.CountAllAsync(_a));
        Assert.Equal((0, 0, 0), await _h.CountAllAsync(_b));
    }

    [Fact]
    public async Task Another_user_cannot_read_change_or_delete_my_contacts_and_interactions()
    {
        Assert.Null(await _h.AsAsync(_b, sp => sp.GetRequiredService<ContactService>().GetAsync(_appA, _contactA)));
        Assert.False(await _h.AsAsync(_b, sp => sp.GetRequiredService<ContactService>().UpdateAsync(_appA, _contactA, new ContactInput { Name = "Changed" })));
        Assert.False(await _h.AsAsync(_b, sp => sp.GetRequiredService<ContactService>().DeleteAsync(_appA, _contactA)));
        Assert.False(await _h.AsAsync(_b, sp => sp.GetRequiredService<InteractionService>().DeleteAsync(_appA, _interactionA)));

        var mine = await _h.AsAsync(_a, sp => sp.GetRequiredService<JobApplicationService>().GetAsync(_appA));
        Assert.Equal("Alice Recruiter", mine!.Contacts.Single().Name);
        Assert.Single(mine.Interactions);
    }

    [Fact]
    public async Task A_child_is_only_reachable_through_its_own_application()
    {
        // B has an application of their own and uses it as the parent while naming A's child ids.
        var appB = (await _h.AsAsync(_b, sp => sp.GetRequiredService<JobApplicationService>().CreateAsync(TenantHarness.SampleApplication("B Corp", "B Role")))).Id;
        Assert.Null(await _h.AsAsync(_b, sp => sp.GetRequiredService<ContactService>().GetAsync(appB, _contactA)));
        Assert.False(await _h.AsAsync(_b, sp => sp.GetRequiredService<ContactService>().DeleteAsync(appB, _contactA)));
        Assert.False(await _h.AsAsync(_b, sp => sp.GetRequiredService<InteractionService>().DeleteAsync(appB, _interactionA)));

        // Even the owner cannot reach their own child through a different application of theirs.
        var appA2 = (await _h.AsAsync(_a, sp => sp.GetRequiredService<JobApplicationService>().CreateAsync(TenantHarness.SampleApplication("A Two", "Role")))).Id;
        Assert.Null(await _h.AsAsync(_a, sp => sp.GetRequiredService<ContactService>().GetAsync(appA2, _contactA)));
        Assert.False(await _h.AsAsync(_a, sp => sp.GetRequiredService<InteractionService>().DeleteAsync(appA2, _interactionA)));
    }

    [Fact]
    public async Task Raw_queries_through_the_context_are_scoped_to_the_current_user()
    {
        var (apps, contacts, interactions) = await _h.AsAsync(_b, async sp =>
        {
            var context = sp.GetRequiredService<ApplicationDbContext>();
            return (await context.JobApplications.CountAsync(), await context.Contacts.CountAsync(), await context.Interactions.CountAsync());
        });
        Assert.Equal((0, 0, 0), (apps, contacts, interactions));

        // Navigation properties are filtered too.
        var appCount = await _h.AsAsync(_b, async sp =>
            await sp.GetRequiredService<ApplicationDbContext>().JobApplications.Include(a => a.Contacts).CountAsync(a => a.Contacts.Any()));
        Assert.Equal(0, appCount);
    }

    [Fact]
    public async Task Nobody_signed_in_sees_no_tenant_data_and_cannot_write_any()
    {
        var visible = await _h.AsAsync(null, async sp => await sp.GetRequiredService<ApplicationDbContext>().JobApplications.CountAsync());
        Assert.Equal(0, visible);

        await Assert.ThrowsAsync<InvalidOperationException>(() => _h.AsAsync(null, sp => sp.GetRequiredService<JobApplicationService>().ListAsync(new JobApplicationQuery())));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _h.AsAsync(null, sp => sp.GetRequiredService<JobApplicationService>().CreateAsync(TenantHarness.SampleApplication())));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _h.AsAsync(null, async sp =>
        {
            var context = sp.GetRequiredService<ApplicationDbContext>();
            context.JobApplications.Add(new JobApplication { Company = "X", JobTitle = "Y", UserId = _a });
            await context.SaveChangesAsync();
        }));
    }

    [Fact]
    public async Task The_context_refuses_to_create_edit_reassign_or_delete_another_users_rows()
    {
        // Create for someone else.
        await Assert.ThrowsAsync<InvalidOperationException>(() => _h.AsAsync(_b, async sp =>
        {
            var context = sp.GetRequiredService<ApplicationDbContext>();
            context.JobApplications.Add(new JobApplication { Company = "X", JobTitle = "Y", UserId = _a });
            await context.SaveChangesAsync();
        }));

        // Edit someone else's row that was loaded by bypassing the filter (as a bug or attacker code might).
        await Assert.ThrowsAsync<InvalidOperationException>(() => _h.AsAsync(_b, async sp =>
        {
            var context = sp.GetRequiredService<ApplicationDbContext>();
            var victim = await context.JobApplications.IgnoreQueryFilters().SingleAsync(a => a.Id == _appA);
            victim.Company = "Hijacked";
            await context.SaveChangesAsync();
        }));

        // Delete someone else's row.
        await Assert.ThrowsAsync<InvalidOperationException>(() => _h.AsAsync(_b, async sp =>
        {
            var context = sp.GetRequiredService<ApplicationDbContext>();
            context.JobApplications.Remove(await context.JobApplications.IgnoreQueryFilters().SingleAsync(a => a.Id == _appA));
            await context.SaveChangesAsync();
        }));

        // Hand someone's row over to a different owner.
        await Assert.ThrowsAsync<InvalidOperationException>(() => _h.AsAsync(_a, async sp =>
        {
            var context = sp.GetRequiredService<ApplicationDbContext>();
            var mine = await context.JobApplications.SingleAsync(a => a.Id == _appA);
            mine.UserId = _b;
            await context.SaveChangesAsync();
        }));

        var after = await _h.AsAsync(_a, sp => sp.GetRequiredService<JobApplicationService>().GetAsync(_appA));
        Assert.Equal("A Corp", after!.Company);
        Assert.Equal((1, 1, 1), await _h.CountAllAsync(_a));
    }

    [Fact]
    public async Task The_database_refuses_a_child_that_points_at_another_users_application()
    {
        // Bypass the services: even code that skips the ownership check cannot attach B's rows to A's application.
        await Assert.ThrowsAsync<DbUpdateException>(() => _h.AsAsync(_b, async sp =>
        {
            var context = sp.GetRequiredService<ApplicationDbContext>();
            context.Contacts.Add(new Contact { JobApplicationId = _appA, Name = "Smuggled" });
            await context.SaveChangesAsync();
        }));
        await Assert.ThrowsAsync<DbUpdateException>(() => _h.AsAsync(_b, async sp =>
        {
            var context = sp.GetRequiredService<ApplicationDbContext>();
            context.Interactions.Add(new Interaction { JobApplicationId = _appA, Summary = "Smuggled", OccurredAt = DateTimeOffset.UtcNow });
            await context.SaveChangesAsync();
        }));
        Assert.Equal((1, 1, 1), await _h.CountAllAsync(_a));
        Assert.Equal((0, 0, 0), await _h.CountAllAsync(_b));
    }

    [Fact]
    public async Task Deleting_a_user_removes_everything_they_own_and_nothing_else()
    {
        await _h.AsAsync(_b, sp => sp.GetRequiredService<JobApplicationService>().CreateAsync(TenantHarness.SampleApplication("B Corp", "B Role")));

        await _h.AsAsync(null, async sp =>
        {
            var context = sp.GetRequiredService<ApplicationDbContext>();
            context.Users.Remove(await context.Users.SingleAsync(u => u.Id == _a));
            await context.SaveChangesAsync();
        });

        Assert.Equal((0, 0, 0), await _h.CountAllAsync(_a));
        Assert.Equal((1, 0, 0), await _h.CountAllAsync(_b));
    }

    [Fact]
    public async Task Deleting_an_application_deletes_its_contacts_and_interactions()
    {
        Assert.True(await _h.AsAsync(_a, sp => sp.GetRequiredService<JobApplicationService>().DeleteAsync(_appA)));
        Assert.Equal((0, 0, 0), await _h.CountAllAsync(_a));
    }

    [Fact]
    public void Application_code_never_bypasses_the_isolation_mechanisms()
    {
        // These APIs ignore or sidestep the global query filters. They are allowed in tests only.
        string[] forbidden = ["IgnoreQueryFilters", ".FindAsync(", ".Find(", "FromSql", "ExecuteSql", "ExecuteDelete", "ExecuteUpdate", "SqlQuery"];
        var root = SourceRoot();
        var offenders = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => File.ReadLines(f).Select((line, index) => (f, index, line)))
            .Where(x => forbidden.Any(token => x.line.Contains(token, StringComparison.Ordinal)))
            .Select(x => $"{Path.GetRelativePath(root, x.f)}:{x.index + 1}: {x.line.Trim()}")
            .ToList();
        Assert.Empty(offenders);
    }

    [Fact]
    public void Every_tenant_entity_has_a_global_query_filter()
    {
        using var scope = new ServiceCollection()
            .AddLogging()
            .AddJobTrackerDataForTests(db.ConnectionString)
            .BuildServiceProvider()
            .CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var tenantTypes = context.Model.GetEntityTypes().Where(t => typeof(ITenantOwned).IsAssignableFrom(t.ClrType)).ToList();

        Assert.NotEmpty(tenantTypes);
        Assert.All(tenantTypes, t => Assert.NotEmpty(t.GetDeclaredQueryFilters()));
        // Every entity with a UserId column must be tenant-owned (so a new table cannot be forgotten).
        // UserVault is the one deliberate exception: key material is read before anyone is signed in (password reset), so it
        // is not tenant-filtered. Only VaultService may touch it (see VaultTests), and everything in it is wrapped keys.
        var withUserId = context.Model.GetEntityTypes()
            .Where(t => t.FindProperty("UserId") is not null
                        && t.ClrType != typeof(Microsoft.AspNetCore.Identity.IdentityUserPasskey<string>)
                        && t.ClrType != typeof(JobTracker.Data.Domain.UserVault))
            .Select(t => t.ClrType).ToList();
        Assert.All(withUserId, type => Assert.True(typeof(ITenantOwned).IsAssignableFrom(type) || type.Name.StartsWith("Identity", StringComparison.Ordinal), $"{type.Name} has a UserId but is not ITenantOwned"));
    }

    private static string SourceRoot([System.Runtime.CompilerServices.CallerFilePath] string file = "")
    {
        var dir = new FileInfo(file).Directory;
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "JobTracker.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}

internal static class TenantTestServices
{
    public static IServiceCollection AddJobTrackerDataForTests(this IServiceCollection services, string connectionString) =>
        JobTracker.Data.Extensions.DataServiceCollectionExtensions.AddJobTrackerData(services, connectionString);
}
