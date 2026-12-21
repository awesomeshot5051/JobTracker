using JobTracker.Data;
using JobTracker.Data.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using MySql.Data.MySqlClient;
using Testcontainers.MariaDb;

namespace JobTracker.Tests.Infrastructure;

/// <summary>
/// Starts a throwaway MariaDB container (local Docker only) and applies the real migrations as a generated
/// SQL script, the same way production migrations are applied. The provider's MigrateAsync() is not used
/// because it does not work against MariaDB.
/// </summary>
public sealed class MariaDbFixture : IAsyncLifetime
{
    private readonly MariaDbContainer _container = new MariaDbBuilder("mariadb:11.4")
        .WithDatabase("jobtracker_test")
        .Build();

    public string ConnectionString => _container.GetConnectionString();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddJobTrackerData(ConnectionString);
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var script = db.GetService<IMigrator>().GenerateScript();

        await using var connection = new MySqlConnection(ConnectionString);
        await connection.OpenAsync();
        await new MySqlScript(connection, script).ExecuteAsync();
    }

    public async Task DisposeAsync() => await _container.DisposeAsync();
}

[CollectionDefinition(Name)]
public sealed class MariaDbCollection : ICollectionFixture<MariaDbFixture>
{
    public const string Name = "MariaDb";
}
