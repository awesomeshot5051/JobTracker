using JobTracker.Data;
using JobTracker.Data.Extensions;
using JobTracker.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using MySql.Data.MySqlClient;

namespace JobTracker.Tests;

/// <summary>
/// The SQL files in /db are what gets applied to a real server. They must match the model, and they must work
/// when applied in order to an empty MariaDB.
/// </summary>
[Collection(MariaDbCollection.Name)]
public sealed class MigrationScriptTests(MariaDbFixture db)
{
    private static readonly string[] Files = ["001_InitialIdentity.sql", "002_AddJobApplications.sql", "003_AddCustomFields.sql"];

    private static string Normalize(string sql) => sql.TrimStart('\uFEFF').Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd();

    private static string DbFolder([System.Runtime.CompilerServices.CallerFilePath] string file = "")
    {
        var dir = new FileInfo(file).Directory;
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "JobTracker.slnx")))
        {
            dir = dir.Parent;
        }

        return Path.Combine(dir!.FullName, "db");
    }

    [Fact]
    public void Committed_scripts_match_what_the_model_generates()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddJobTrackerData(db.ConnectionString);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var migrator = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().GetService<IMigrator>();
        var ids = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.GetMigrations().ToList();

        Assert.Equal(Files.Length, ids.Count);
        string? previous = null;
        for (var i = 0; i < ids.Count; i++)
        {
            var generated = migrator.GenerateScript(previous, ids[i]);
            var committed = File.ReadAllText(Path.Combine(DbFolder(), Files[i]));
            Assert.True(
                Normalize(generated) == Normalize(committed),
                $"db/{Files[i]} is out of date with the model. Regenerate it (see docs/migrations.md).");
            previous = ids[i];
        }
    }

    [Fact]
    public async Task Scripts_applied_in_order_build_a_working_schema()
    {
        // A separate, empty MariaDB so the scripts really start from nothing.
        await using var container = new Testcontainers.MariaDb.MariaDbBuilder("mariadb:11.4").WithDatabase("jt_incremental").Build();
        await container.StartAsync();
        await using var connection = new MySqlConnection(container.GetConnectionString());
        await connection.OpenAsync();
        foreach (var file in Files)
        {
            await new MySqlScript(connection, File.ReadAllText(Path.Combine(DbFolder(), file)).TrimStart('\uFEFF')).ExecuteAsync();
        }

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name IN ('AspNetUsers','JobApplications','Contacts','Interactions','AspNetUserPasskeys','CustomFieldDefinitions')";
        Assert.Equal(6L, Convert.ToInt64(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture));

        command.CommandText = "SELECT COLUMN_TYPE FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'AspNetUsers' AND column_name = 'LockoutEnd'";
        Assert.Equal("datetime(6)", Convert.ToString(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture));

        command.CommandText = "SELECT COUNT(*) FROM __EFMigrationsHistory";
        Assert.Equal(3L, Convert.ToInt64(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture));
    }
}
