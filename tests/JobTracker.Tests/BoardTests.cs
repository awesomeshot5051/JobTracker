using System.Net;
using System.Text.RegularExpressions;
using JobTracker.Tests.Infrastructure;

namespace JobTracker.Tests;

[Collection(MariaDbCollection.Name)]
public sealed partial class BoardTests(MariaDbFixture db) : IAsyncLifetime
{
    private AppFactory _factory = null!;

    public Task InitializeAsync()
    {
        _factory = new AppFactory(db.ConnectionString);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private static async Task<string> AddAsync(HttpClient client, string company, string status)
    {
        var response = await FormHelper.PostFormAsync(client, "/Applications/Create", new Dictionary<string, string>
        {
            ["Input.Company"] = company, ["Input.JobTitle"] = "Role", ["Input.Status"] = status,
            ["Input.EmploymentType"] = "FullTime", ["Input.WorkArrangement"] = "Remote",
        });
        return IdRegex().Match(response.Headers.Location!.OriginalString).Groups[1].Value;
    }

    private static string Column(string html, string status)
    {
        var start = html.IndexOf($"aria-label=\"{status}\"", StringComparison.Ordinal);
        Assert.True(start >= 0, $"no {status} column");
        var next = html.IndexOf("<section class=\"board-column\"", start + 10, StringComparison.Ordinal);
        return next < 0 ? html[start..] : html[start..next];
    }

    [Fact]
    public async Task Applications_appear_in_their_status_column_and_can_be_moved()
    {
        var user = await TestUsers.CreateAsync(_factory);
        var id = await AddAsync(user.Client, "Mover Co", "Applied");
        await AddAsync(user.Client, "Offer Co", "Offer");

        var board = await user.Client.GetStringAsync("/Applications/Board");
        Assert.Contains("Mover Co", Column(board, "Applied"), StringComparison.Ordinal);
        Assert.DoesNotContain("Mover Co", Column(board, "Offer"), StringComparison.Ordinal);
        Assert.Contains("Offer Co", Column(board, "Offer"), StringComparison.Ordinal);

        var move = await FormHelper.PostFormAsync(user.Client, "/Applications/Board?handler=Move",
            new Dictionary<string, string> { ["id"] = id, ["status"] = "Interviewing" }, tokenFromPath: "/Applications/Board");
        Assert.Equal(HttpStatusCode.Redirect, move.StatusCode);

        var after = await user.Client.GetStringAsync("/Applications/Board");
        Assert.Contains("Mover Co", Column(after, "Interviewing"), StringComparison.Ordinal);
        Assert.DoesNotContain("Mover Co", Column(after, "Applied"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_board_shows_only_my_applications_and_cannot_move_someone_elses()
    {
        var owner = await TestUsers.CreateAsync(_factory);
        var other = await TestUsers.CreateAsync(_factory);
        var id = await AddAsync(owner.Client, "Owner Board Co", "Applied");

        Assert.DoesNotContain("Owner Board Co", await other.Client.GetStringAsync("/Applications/Board"), StringComparison.Ordinal);

        await FormHelper.PostFormAsync(other.Client, "/Applications/Board?handler=Move",
            new Dictionary<string, string> { ["id"] = id, ["status"] = "Rejected" }, tokenFromPath: "/Applications/Board");
        Assert.Contains("Owner Board Co", Column(await owner.Client.GetStringAsync("/Applications/Board"), "Applied"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_board_needs_a_full_session_and_follows_the_page_rules()
    {
        using var anonymous = _factory.CreateBrowser();
        Assert.Equal(HttpStatusCode.Redirect, (await anonymous.GetAsync("/Applications/Board")).StatusCode);

        var user = await TestUsers.CreateAsync(_factory);
        var response = await user.Client.GetAsync("/Applications/Board");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.DoesNotMatch(@"<script(?![^>]*\bsrc=)", html);
        Assert.DoesNotContain("style=", html, StringComparison.Ordinal);
        Assert.Equal(9, Regex.Count(html, "class=\"board-column\""));
    }

    [GeneratedRegex(@"[?&]id=([0-9a-fA-F-]{36})")]
    private static partial Regex IdRegex();
}
