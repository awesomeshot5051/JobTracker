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
    private static readonly string[] Files = ["001_InitialIdentity.sql", "002_AddJobApplications.sql", "003_AddCustomFields.sql", "004_AddEncryptionVault.sql"];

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
        command.CommandText = "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name IN ('AspNetUsers','JobApplications','Contacts','Interactions','AspNetUserPasskeys','CustomFieldDefinitions','UserVaults')";
        Assert.Equal(7L, Convert.ToInt64(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture));

        command.CommandText = "SELECT COLUMN_TYPE FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'AspNetUsers' AND column_name = 'LockoutEnd'";
        Assert.Equal("datetime(6)", Convert.ToString(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture));

        command.CommandText = "SELECT COUNT(*) FROM __EFMigrationsHistory";
        Assert.Equal(4L, Convert.ToInt64(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task Upgrading_a_database_that_already_holds_data_keeps_every_row_and_value()
    {
        // The real upgrade path: a server on scripts 001 to 003 with users' data in it, then script 004 applied on top.
        await using var container = new Testcontainers.MariaDb.MariaDbBuilder("mariadb:11.4").WithDatabase("jt_upgrade").Build();
        await container.StartAsync();
        await using var connection = new MySqlConnection(container.GetConnectionString());
        await connection.OpenAsync();
        foreach (var file in Files.Take(3))
        {
            await new MySqlScript(connection, File.ReadAllText(Path.Combine(DbFolder(), file)).TrimStart('\uFEFF')).ExecuteAsync();
        }

        async Task<object?> Scalar(string sql)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            var value = await command.ExecuteScalarAsync();
            return value is DBNull ? null : value;
        }

        async Task Execute(string sql)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }

        await Execute("INSERT INTO AspNetUsers (Id, UserName, NormalizedUserName, Email, NormalizedEmail, EmailConfirmed, SecurityStamp, ConcurrencyStamp, PhoneNumberConfirmed, TwoFactorEnabled, LockoutEnabled, AccessFailedCount, CreatedAt) " +
            "VALUES ('u1', 'a@example.test', 'A@EXAMPLE.TEST', 'a@example.test', 'A@EXAMPLE.TEST', 1, 's', 'c', 0, 0, 1, 0, NOW(6))");
        await Execute("INSERT INTO JobApplications (Id, UserId, Company, JobTitle, EmploymentType, WorkArrangement, Status, PayMin, PayMax, Notes, CustomFieldsJson, CreatedAt, UpdatedAt, StatusChangedAt) " +
            "VALUES ('a1', 'u1', 'Upgrade Co', 'Upgrade Title', 'FullTime', 'Remote', 'Applied', 123456.75, 234567, 'upgrade notes', '{\"k\":\"v\"}', NOW(6), NOW(6), NOW(6))");
        await Execute("INSERT INTO Contacts (Id, UserId, JobApplicationId, Name, Email, CreatedAt) VALUES ('c1', 'u1', 'a1', 'Upgrade Person', 'p@example.test', NOW(6))");
        await Execute("INSERT INTO Interactions (Id, UserId, JobApplicationId, OccurredAt, Type, Summary, CreatedAt) VALUES ('i1', 'u1', 'a1', NOW(6), 'Note', 'upgrade summary', NOW(6))");
        await Execute("INSERT INTO CustomFieldDefinitions (Id, UserId, Name, Type, CreatedAt) VALUES ('d1', 'u1', 'Upgrade Field', 'Text', NOW(6))");

        await new MySqlScript(connection, File.ReadAllText(Path.Combine(DbFolder(), Files[3])).TrimStart('\uFEFF')).ExecuteAsync();

        // Nothing was lost or changed: the old plain values are still there (users convert them when they set up their vault).
        Assert.Equal("Upgrade Co", await Scalar("SELECT Company FROM JobApplications WHERE Id = 'a1'"));
        Assert.Equal("upgrade notes", await Scalar("SELECT Notes FROM JobApplications WHERE Id = 'a1'"));
        Assert.Equal("{\"k\":\"v\"}", await Scalar("SELECT CustomFieldsJson FROM JobApplications WHERE Id = 'a1'"));
        Assert.Equal(123456.75m, Convert.ToDecimal(await Scalar("SELECT PayMin FROM JobApplications WHERE Id = 'a1'"), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("Upgrade Person", await Scalar("SELECT Name FROM Contacts WHERE Id = 'c1'"));
        Assert.Equal("upgrade summary", await Scalar("SELECT Summary FROM Interactions WHERE Id = 'i1'"));
        Assert.Equal("Upgrade Field", await Scalar("SELECT Name FROM CustomFieldDefinitions WHERE Id = 'd1'"));

        // The columns can now hold the encrypted envelope: text types, and no leftover JSON check on the values column.
        Assert.Equal("text", await Scalar("SELECT DATA_TYPE FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'JobApplications' AND column_name = 'Company'"));
        Assert.Equal("mediumtext", await Scalar("SELECT DATA_TYPE FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'JobApplications' AND column_name = 'CustomFieldsJson'"));
        Assert.Equal("mediumtext", await Scalar("SELECT DATA_TYPE FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'JobApplications' AND column_name = 'Notes'"));
        await Execute("UPDATE JobApplications SET CustomFieldsJson = 'jt1.not-json-at-all' WHERE Id = 'a1'");
        Assert.Equal("text", await Scalar("SELECT DATA_TYPE FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'JobApplications' AND column_name = 'Pay'"));
        Assert.Null(await Scalar("SELECT Pay FROM JobApplications WHERE Id = 'a1'"));

        // Names are encrypted now, so two fields may share a stored value and the foreign key still has its index.
        await Execute("INSERT INTO CustomFieldDefinitions (Id, UserId, Name, Type, CreatedAt) VALUES ('d2', 'u1', 'Upgrade Field', 'Text', NOW(6))");
        Assert.Equal(1L, Convert.ToInt64(await Scalar("SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema = DATABASE() AND table_name = 'CustomFieldDefinitions' AND index_name = 'IX_CustomFieldDefinitions_UserId'"), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(0L, Convert.ToInt64(await Scalar("SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema = DATABASE() AND table_name = 'CustomFieldDefinitions' AND index_name = 'IX_CustomFieldDefinitions_UserId_Name'"), System.Globalization.CultureInfo.InvariantCulture));

        // The new table cascades with the account like every other.
        await Execute("INSERT INTO UserVaults (UserId, FormatVersion, TracksPassword, PassphraseSalt, KdfMemoryKiB, KdfIterations, KdfParallelism, PassphraseWrappedKey, RecoveryWrappedKey, CreatedAt, PassphraseChangedAt, RecoveryKeyCreatedAt) " +
            "VALUES ('u1', 1, 1, UNHEX('00112233445566778899AABBCCDDEEFF'), 1024, 1, 1, 'jt1.a', 'jt1.b', NOW(6), NOW(6), NOW(6))");
        await Execute("DELETE FROM AspNetUsers WHERE Id = 'u1'");
        Assert.Equal(0L, Convert.ToInt64(await Scalar("SELECT COUNT(*) FROM UserVaults"), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(0L, Convert.ToInt64(await Scalar("SELECT COUNT(*) FROM JobApplications"), System.Globalization.CultureInfo.InvariantCulture));
    }
}
