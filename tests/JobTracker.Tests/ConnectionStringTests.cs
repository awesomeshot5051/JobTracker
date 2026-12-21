using JobTracker.Data.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace JobTracker.Tests;

public sealed class ConnectionStringTests
{
    [Theory]
    [InlineData("Server=db;Database=x;Uid=u;Pwd=p;SslMode=None;")]
    [InlineData("Server=db;Database=x;Uid=u;Pwd=p;SslMode=Sometimes;")]
    public void A_bad_connection_string_fails_at_startup_with_a_clear_message(string connectionString)
    {
        var error = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddJobTrackerData(connectionString));
        Assert.Contains("connection string", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Server=db;Database=x;Uid=u;Pwd=p;SslMode=Disabled;")]
    [InlineData("Server=db;Database=x;Uid=u;Pwd=p;SslMode=VerifyCA;SslCa=/certs/ca.crt;")]
    [InlineData("Server=db;Database=x;Uid=u;Pwd=p;SslMode=Required;")]
    public void Documented_connection_strings_are_accepted(string connectionString) =>
        new ServiceCollection().AddJobTrackerData(connectionString);
}
