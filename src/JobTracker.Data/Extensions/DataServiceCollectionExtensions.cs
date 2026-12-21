using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace JobTracker.Data.Extensions;

public static class DataServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="ApplicationDbContext"/> against MariaDB/MySQL using the least-privilege
    /// runtime connection string. The migration user is never used at runtime.
    /// </summary>
    public static IServiceCollection AddJobTrackerData(this IServiceCollection services, string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        // The DbContext reads the Identity schema version from IdentityOptions, so this must be
        // identical at runtime and at design time (see DesignTimeDbContextFactory).
        services.Configure<IdentityOptions>(o =>
        {
            o.Stores.SchemaVersion = IdentitySchemaVersions.Version3;
            o.Stores.MaxLengthForKeys = 128;
        });

        services.AddDbContext<ApplicationDbContext>(o => o
            .UseMySQL(connectionString)
            // Expected: Identity maps IdentityPasskeyData first, then ApplicationDbContext replaces that mapping
            // with a JSON string column the MySQL provider can handle. The warning is only noise.
            .ConfigureWarnings(w => w.Ignore(CoreEventId.MappedEntityTypeIgnoredWarning)));
        return services;
    }
}
