using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Engine;

/// <summary>
/// Pointers written with Remember/Recall (<see cref="TestSets.IndexedPointers"/>): a chain through <c>{recall}</c>, one
/// with a constant added, and a pointer picked from a table by an index the game keeps elsewhere, which the stub
/// follows itself every frame (KEEP_INDEX / ADD_INDEX).
/// </summary>
public class IndexedPointerTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public IndexedPointerTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.IndexedPointers(_server.Url))
            .GivenUnlockAccepted(501)
            .GivenUnlockAccepted(502)
            .GivenUnlockAccepted(503);
        _app = new CompanionHarness(_server);
        // S = 0x02002000; the table at 0x02003000 points at 0x02004100 (entry 1) and 0x02004200 (entry 2); index 1
        _app.Ds.Write32(0x02001000, 0x02002000);
        _app.Ds.Write32(0x02002004, 0x02003000);
        _app.Ds.Write8(0x02002008, 1);
        _app.Ds.Write32(0x02003004, 0x02004100);
        _app.Ds.Write32(0x02003008, 0x02004200);
        _app.Ds.Write32(0x0200200C, 0x02005000);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenTheTableEntryTheIndexPicks_WhenItsValueMatches_ThenTheAchievementUnlocksWithoutMisses()
    {
        // Arrange
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();

        // Act
        _app.Ds.Write8(0x02004110, 7);

        // Assert
        await _app.WaitForUnlockRequest(501, hardcore: false);
        (await _app.Engine.GetStatusAsync()).Stats.Misses.ShouldBe(0, string.Join("\n", _app.Log));
    }

    [AvaloniaFact]
    public async Task GivenAStubWithIndexedPointers_WhenTheGameLoads_ThenThePlanFollowsTheTableAndNothingIsUnsupported()
    {
        // Arrange: (constructor)

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitForRunningGame();
        var plan = _app.Status!.Plan.ShouldNotBeNull();
        plan.Unsupported.ShouldBeEmpty();
        plan.Entries.ShouldContain(e => e.AddsIndex);
        plan.Entries.ShouldContain(e => e.KeepsIndex);
    }

    [AvaloniaFact]
    public async Task GivenAnotherTableEntryMatchesAlready_WhenTheGameChangesTheIndex_ThenTheAchievementUnlocks()
    {
        // Arrange: entry 2 holds the value, the index still points at entry 1
        _app.Ds.Write8(0x02004210, 7);
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();

        // Act
        _app.Ds.Write8(0x02002008, 2);

        // Assert
        await _app.WaitForUnlockRequest(501, hardcore: false);
        (await _app.Engine.GetStatusAsync()).Stats.Misses.ShouldBe(0, string.Join("\n", _app.Log));
    }

    [AvaloniaFact]
    public async Task GivenAChainThroughRecall_WhenTheValueBehindItMatches_ThenTheAchievementUnlocks()
    {
        // Arrange
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();

        // Act
        _app.Ds.Write8(0x02005020, 9);

        // Assert
        await _app.WaitForUnlockRequest(502, hardcore: false);
    }

    [AvaloniaFact]
    public async Task GivenARecalledPointerPlus16_WhenTheValueBehindItMatches_ThenTheAchievementUnlocks()
    {
        // Arrange
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();

        // Act
        _app.Ds.Write8(0x02005030, 5);

        // Assert
        await _app.WaitForUnlockRequest(503, hardcore: false);
    }
}
