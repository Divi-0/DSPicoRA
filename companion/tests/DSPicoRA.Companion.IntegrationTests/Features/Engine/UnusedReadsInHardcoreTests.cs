using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.Features.WatchPlanning;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Engine;

/// <summary>
/// rc_client processes leaderboards only in Hardcore. A switch to Casual mid-game leaves their reads out of the watch
/// list.
/// </summary>
public class UnusedReadsInHardcoreTests : IDisposable
{
    // xunit builds the class for every test: each test gets its own server, which takes the login and has the game with
    // leaderboards (TestSets.Leaderboards), and its own companion with Hardcore saved
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public UnusedReadsInHardcoreTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.Leaderboards(_server.Url));
        _app = new CompanionHarness(_server, hardcore: true);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenAHardcoreGameWithLeaderboards_WhenSwitchingToCasual_ThenTheLeaderboardBytesLeaveTheList()
    {
        // Arrange
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();
        var hardcorePlan = _app.Status!.Plan.ShouldNotBeNull();

        // Act
        _app.Click(_app.CasualSegment);

        // Assert
        await _app.WaitForStatus(s => s.Plan is { } p && p != hardcorePlan, "a new watch list in Casual");
        var casualPlan = _app.Status!.Plan!;
        Reads(hardcorePlan, 0x02000401).ShouldBeTrue();  // "Best Time" value
        Reads(casualPlan, 0x02000401).ShouldBeFalse();
        Reads(casualPlan, 0x02000300).ShouldBeTrue();    // the Measured achievement stays
    }

    /// <summary>A plain entry of the plan delivers the byte at this DS address.</summary>
    private static bool Reads(WatchPlan plan, uint dsAddress) =>
        plan.Entries.Any(e => !e.Relative && dsAddress >= e.Address && dsAddress < e.Address + (uint)e.Size);
}
