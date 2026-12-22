using JobTracker.Data.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace JobTracker.Tests;

public sealed class ConnectionStringTests
{
    [Theory]
    [InlineData("Server=db;Database=x;Uid=u;Pwd=p;SslMode=None;")]
    [InlineData("Server=db;Database=x;Uid=u;Pwd=p;SslMode=Sometimes;")]
    [InlineData("Server=Server=192.0.2.10;Port=3306;Database=x;Uid=u;Pwd=p;")] // the setting name's "Server=" typed twice
    [InlineData("Server=db host;Database=x;Uid=u;Pwd=p;")]
    public void A_bad_connection_string_fails_at_startup_with_a_clear_message(string connectionString)
    {
        var error = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddJobTrackerData(connectionString));
        Assert.Contains("connection string", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Pwd", error.Message, StringComparison.Ordinal); // never echo the password
        Assert.DoesNotContain("Pwd=p", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Server=db;Database=x;Uid=u;Pwd=p;SslMode=Disabled;")]
    [InlineData("Server=db;Database=x;Uid=u;Pwd=p;SslMode=VerifyCA;SslCa=/certs/ca.crt;")]
    [InlineData("Server=db;Database=x;Uid=u;Pwd=p;SslMode=Required;")]
    [InlineData("Server=192.0.2.10;Port=3306;Database=x;Uid=u;Pwd=p;SslMode=Disabled;")]
    [InlineData("Server=db.example.com;Database=x;Uid=u;Pwd=p;")]
    public void Documented_connection_strings_are_accepted(string connectionString) =>
        new ServiceCollection().AddJobTrackerData(connectionString);
}
