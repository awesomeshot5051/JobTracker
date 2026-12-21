using JobTracker.Data.Extensions;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.DependencyInjection;

namespace JobTracker.Data;

/// <summary>
/// Used only by "dotnet ef" to build the model and generate migration SQL scripts.
/// Generating a script does not connect to the database. The placeholder below carries no credentials.
/// </summary>
public class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<ApplicationDbContext>
{
    public const string MigrationConnectionVariable = "JOBTRACKER_MIGRATION_CONNECTION";

    public ApplicationDbContext CreateDbContext(string[] args)
    {
        var connection = Environment.GetEnvironmentVariable(MigrationConnectionVariable)
                         ?? "Server=localhost;Database=jobtracker;Uid=placeholder;Pwd=placeholder;";

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddJobTrackerData(connection);
        // The provider is deliberately not disposed: the context it hands out needs it for the tool's lifetime.
#pragma warning disable CA2000
        return services.BuildServiceProvider().GetRequiredService<ApplicationDbContext>();
#pragma warning restore CA2000
    }
}
