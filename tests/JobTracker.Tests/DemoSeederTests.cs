using JobTracker.Data;
using JobTracker.Data.Identity;
using JobTracker.Tests.Infrastructure;
using JobTracker.Web.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace JobTracker.Tests;

[Collection(MariaDbCollection.Name)]
public sealed class DemoSeederTests(MariaDbFixture db)
{
    private sealed class Env(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    [Fact]
    public async Task Seeding_refuses_to_run_outside_development_and_creates_nothing()
    {
        await using var factory = new AppFactory(db.ConnectionString);
        using var output = new StringWriter();
        async Task<int> UserCount()
        {
            using var scope = factory.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().Users.CountAsync();
        }

        var before = await UserCount();
        var code = await DemoDataSeeder.RunAsync(factory.Services, new Env(Environments.Production), output);

        Assert.Equal(2, code);
        Assert.Contains("only runs in the Development environment", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(before, await UserCount());
    }

    [Fact]
    public async Task Seeding_creates_a_usable_demo_account_once_with_a_random_password()
    {
        await using var factory = new AppFactory(db.ConnectionString);
        using var first = new StringWriter();

        // The shared test database may already hold a demo account from an earlier run of this test.
        using (var cleanup = factory.Services.CreateScope())
        {
            var users = cleanup.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            if (await users.FindByEmailAsync(DemoDataSeeder.DemoEmail) is { } old)
            {
                await users.DeleteAsync(old);
            }
        }

        Assert.Equal(0, await DemoDataSeeder.RunAsync(factory.Services, new Env(Environments.Development), first));
        var text = first.ToString();
        Assert.Contains("Password:", text, StringComparison.Ordinal);
        var password = text.Split('\n').Single(l => l.Contains("Password:", StringComparison.Ordinal)).Split(':')[1].Trim();
        Assert.Equal(24, password.Length);
        Assert.Matches(@"Recovery key \(for the vault\): [A-Z2-7]{4}(-[A-Z2-7]{4}){7}", text);

        using var scope = factory.Services.CreateScope();
        var provider = scope.ServiceProvider;
        var user = (await provider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(DemoDataSeeder.DemoEmail))!;
        Assert.True(user.EmailConfirmed);
        Assert.True(await provider.GetRequiredService<UserManager<ApplicationUser>>().CheckPasswordAsync(user, password));

        var context = provider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(12, await context.JobApplications.IgnoreQueryFilters().CountAsync(a => a.UserId == user.Id));
        Assert.Equal(2, await context.CustomFieldDefinitions.IgnoreQueryFilters().CountAsync(d => d.UserId == user.Id));
        Assert.True(await context.Contacts.IgnoreQueryFilters().AnyAsync(c => c.UserId == user.Id));
        Assert.True(await context.Interactions.IgnoreQueryFilters().AnyAsync(i => i.UserId == user.Id));

        // The demo data is encrypted like any other: none of it is readable in the database.
        var dump = await RawDb.DumpEverythingAsync(db.ConnectionString);
        foreach (var plain in new[] { "Northwind Labs", "Backend Engineer", "Demo data. Replace with your own.", "alex1@example.test", "Visa sponsorship", "Demo timeline entry." })
        {
            Assert.DoesNotContain(plain, dump, StringComparison.Ordinal);
        }

        // A second run leaves the account alone and prints no password.
        using var second = new StringWriter();
        Assert.Equal(0, await DemoDataSeeder.RunAsync(factory.Services, new Env(Environments.Development), second));
        Assert.Contains("already exists", second.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Password:", second.ToString(), StringComparison.Ordinal);
        Assert.Equal(12, await context.JobApplications.IgnoreQueryFilters().CountAsync(a => a.UserId == user.Id));
    }
}
