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

        // Fail at startup with a clear message instead of on the first request.
        try
        {
            var parsed = new MySql.Data.MySqlClient.MySqlConnectionStringBuilder(connectionString);
            // "Server=Server=db;..." parses, with a host name of "Server=db", and then fails at the first query with
            // "The host name or IP address is invalid". A host is only a name or an address.
            if (parsed.Server.Any(c => c is '=' or ';' or '"' or '\'' || char.IsWhiteSpace(c)))
            {
                throw new ArgumentException(
                    $"the Server value is \"{parsed.Server}\", which is not a host name or address. " +
                    "The value of the setting is the whole connection string and starts with Server=; if the setting is written as " +
                    "ConnectionStrings__Runtime=Server=..., do not repeat Server= or add quotes.");
            }
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            throw new InvalidOperationException("ConnectionStrings:Runtime is not a valid MySQL/MariaDB connection string: " + ex.Message, ex);
        }

        // The DbContext reads the Identity schema version from IdentityOptions, so this must be
        // identical at runtime and at design time (see DesignTimeDbContextFactory).
        services.Configure<IdentityOptions>(o =>
        {
            o.Stores.SchemaVersion = IdentitySchemaVersions.Version3;
            o.Stores.MaxLengthForKeys = 128;
        });

        services.AddDbContext<ApplicationDbContext>(o =>
        {
            o.UseMySQL(connectionString)
                // Expected: Identity maps IdentityPasskeyData first, then ApplicationDbContext replaces that mapping
                // with a JSON string column the MySQL provider can handle. The warning is only noise.
                .ConfigureWarnings(w => w.Ignore(CoreEventId.MappedEntityTypeIgnoredWarning));
            // Decrypts encrypted columns as entities are created (see ApplicationDbContext.Encryption.cs).
            o.AddInterceptors(DecryptingMaterializationInterceptor.Instance);
        });
        return services;
    }
}
