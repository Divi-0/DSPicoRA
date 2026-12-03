using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;
using DSPicoRA.Companion.Shared.Rcheevos;
using static DSPicoRA.Companion.IntegrationTests.Support.RaServerMock;

namespace DSPicoRA.Companion.IntegrationTests.Features.Leaderboards;

/// <summary>
/// A game with leaderboards and a Measured achievement, in Casual: the boards reach the companion (hidden ones left
/// out, inactive in Casual), their entries come through the shim, and the list's Measured progress follows the game
/// without the UI asking.
/// </summary>
public class LeaderboardTests : IDisposable
{
    // xunit builds the class for every test: each test gets its own server, which takes the login, has the game
    // (TestSets.Leaderboards) and the entries of board 301, and its own companion in Casual
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;
    private volatile IReadOnlyList<RcLeaderboard>? _boards;
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _progress = new();

    public LeaderboardTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.Leaderboards(_server.Url))
            .GivenLeaderboardEntries(301, totalEntries: 4,
                new LeaderboardEntry("alpha", 1, 6000, 1764600000),
                new LeaderboardEntry("bravo", 2, 6060, 1764600001))
            .GivenLeaderboardEntriesAroundUser(301, "tester", totalEntries: 4,
                new LeaderboardEntry("bravo", 2, 6060, 1764600001),
                new LeaderboardEntry("tester", 3, 6120, 1764600002),
                new LeaderboardEntry("delta", 4, 6180, 1764600003));
        _app = new CompanionHarness(_server);
        _app.Engine.LeaderboardsChanged += list => _boards = list;
        _app.Engine.AchievementProgressChanged += list => _progress.Enqueue(list.Single(a => a.Id == 201).MeasuredProgress);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenASetWithAHiddenBoard_WhenTheGameLoads_ThenTheOtherBoardsArriveInOrderAndInactiveInCasual()
    {
        // Arrange: three boards, 303 hidden by the server; the companion is in Casual (constructor)

        // Act
        await LogInAndWaitForTheGameAsync();

        // Assert
        var boards = _boards.ShouldNotBeNull();
        boards.Select(b => b.Id).ShouldBe([301u, 302u]);
        boards.Select(b => b.DisplayOrder).ShouldBe([0u, 1u]);
        var time = boards[0];
        time.Title.ShouldBe("Best Time");
        time.Format.ShouldBe(RcLeaderboard.FormatTime);
        time.LowerIsBetter.ShouldBeTrue();
        boards[1].LowerIsBetter.ShouldBeFalse();
        // Casual: rc_client keeps leaderboards inactive (they run in hardcore only)
        boards.ShouldAllBe(b => b.State == RcLeaderboard.StateInactive);
    }

    [AvaloniaFact]
    public async Task GivenTheGameIsRunning_WhenFetchingTheTopOfABoard_ThenTheEntriesComeBackFormatted()
    {
        // Arrange
        await LogInAndWaitForTheGameAsync();

        // Act
        var top = await _app.Engine.FetchLeaderboardEntriesAsync(301, 1, 2);

        // Assert
        top.Result.Ok.ShouldBeTrue(top.Result.Error);
        var entries = top.Entries.ShouldNotBeNull();
        entries.TotalEntries.ShouldBe(4u);
        entries.Entries.Select(e => e.User).ShouldBe(["alpha", "bravo"]);
        entries.UserIndex.ShouldBe(-1);
        var first = entries.Entries[0];
        first.Rank.ShouldBe(1u);
        first.Submitted.ShouldBe(1764600000);
        first.Score.ShouldBe("1:40.00"); // TIME is frames at 60/s: 6000 frames
        _server.Calls("lbinfo").ShouldContain(c => c.Form["i"] == "301" && c.Form["c"] == "2" && c.Form["u"] == null);
    }

    [AvaloniaFact]
    public async Task GivenTheGameIsRunning_WhenFetchingTheEntriesAroundTheUser_ThenTheUsersEntryComesBack()
    {
        // Arrange
        await LogInAndWaitForTheGameAsync();

        // Act
        var mine = await _app.Engine.FetchLeaderboardEntriesAroundUserAsync(301, 1);

        // Assert
        mine.Result.Ok.ShouldBeTrue(mine.Result.Error);
        var user = mine.Entries.ShouldNotBeNull().UserEntry.ShouldNotBeNull();
        user.User.ShouldBe("tester");
        user.Rank.ShouldBe(3u);
        _server.Calls("lbinfo").ShouldContain(c => c.Form["i"] == "301" && c.Form["u"] == "tester");
    }

    [AvaloniaFact]
    public async Task GivenTheListShowsMeasuredProgress_WhenTheValueMovesAgain_ThenTheListFollows()
    {
        // Arrange
        await LogInAndWaitForTheGameAsync();
        _app.Ds.Write8(0x02000300, 4);
        await _app.WaitFor(() => _progress.Contains("4/10"), "the progress 4/10");

        // Act
        _app.Ds.Write8(0x02000300, 6);

        // Assert: the list follows within a second or two, no progress indicator needed
        await _app.WaitFor(() => _progress.Contains("6/10"), "the progress 6/10");
    }

    /// <summary>Logs in through the form and waits until the engine evaluates the game's frames.</summary>
    private async Task LogInAndWaitForTheGameAsync()
    {
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();
    }
}
