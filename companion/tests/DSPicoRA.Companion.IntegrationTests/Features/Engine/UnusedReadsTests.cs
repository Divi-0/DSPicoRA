using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.Features.WatchPlanning;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Engine;

/// <summary>
/// The watch list carries only what rcheevos evaluates: an achievement already unlocked needs none of its reads. rcheevos
/// still reads them every frame, from bytes the DS no longer sends; those reads are no misses (nothing learns them back).
/// </summary>
public class UnusedReadsTests : IDisposable
{
    // xunit builds the class for every test: each test gets its own server, which takes the login and every unlock
    // (the test gives it the game with the unlocks it needs), and its own companion in Casual
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public UnusedReadsTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenUnlockAccepted(101)
            .GivenUnlockAccepted(102)
            .GivenUnlockAccepted(103)
            .GivenUnlockAccepted(104);
        _app = new CompanionHarness(_server); // logged out: nothing loads before the test's game is in
        // pointers: 0x02001000 -> struct at 0x02100000; struct +0x20 -> struct at 0x02200000
        _app.Ds.Write32(0x02001000, 0x02100000);
        _app.Ds.Write32(0x02100020, 0x02200000);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenThePlainAchievementIsUnlockedAlready_WhenTheGameLoads_ThenThePlanLeavesOutItsBytes()
    {
        // Arrange
        _server.GivenGame(CompanionHarness.Hash, TestSets.PointerChains(_server.Url), casualUnlocks: [101]);

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitForRunningGame();
        var plan = _app.Status!.Plan.ShouldNotBeNull();
        Reads(plan, 0x02000001).ShouldBeFalse();
        Reads(plan, 0x02000002).ShouldBeFalse();
        Reads(plan, 0x02000100).ShouldBeTrue(); // the delta achievement's byte stays
        plan.NotInUse.ShouldBeGreaterThan(0);
    }

    [AvaloniaFact]
    public async Task GivenThePlainAchievementIsUnlockedAlready_WhenTheGameRuns_ThenItsUnsentBytesCountNoMiss()
    {
        // Arrange
        _server.GivenGame(CompanionHarness.Hash, TestSets.PointerChains(_server.Url), casualUnlocks: [101]);

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert: rcheevos reads 0x0001 and 0x0002 every frame, the DS never sent them
        await _app.WaitForRunningGame();
        await _app.WaitForFrames(60);
        (await _app.Engine.GetStatusAsync()).Stats.Misses.ShouldBe(0, string.Join("\n", _app.Log));
        _app.Log.ShouldNotContain(line => line.Contains("Learned read"));
    }

    [AvaloniaFact]
    public async Task GivenTheGameIsRunning_WhenThePlainAchievementUnlocks_ThenTheDsGetsAListWithoutItsBytes()
    {
        // Arrange
        _server.GivenGame(CompanionHarness.Hash, TestSets.PointerChains(_server.Url));
        await LogInAndWaitForTheGameAsync();

        // Act
        _app.Ds.Write8(0x02000001, 3);
        _app.Ds.Write8(0x02000002, 7);

        // Assert
        await _app.WaitForUnlockRequest(101, hardcore: false);
        await _app.WaitForStatus(s => s.Plan is { } p && !Reads(p, 0x02000001), "a watch list without 0x02000001");
        await _app.WaitForFrames(60);
        (await _app.Engine.GetStatusAsync()).Stats.Misses.ShouldBe(0, string.Join("\n", _app.Log));
    }

    [AvaloniaFact]
    public async Task GivenTheTwoLevelChainIsUnlockedAlready_WhenTheSharedRootPointerMoves_ThenTheOneLevelChainUnlocksWithoutMisses()
    {
        // Arrange: 103 reads root -> +0x20 -> +0x08; only 102 (root -> +0x10) is left to evaluate
        _server.GivenGame(CompanionHarness.Hash, TestSets.PointerChains(_server.Url), casualUnlocks: [103]);
        await LogInAndWaitForTheGameAsync();

        // Act: rcheevos still follows 103's chain from the new root, to bytes the DS doesn't send
        _app.Ds.Write8(0x02180010, 5);
        _app.Ds.Write32(0x02001000, 0x02180000);

        // Assert
        await _app.WaitForUnlockRequest(102, hardcore: false);
        _app.Status!.Plan.ShouldNotBeNull().Entries.ShouldNotContain(e => e.ToString() == "*+0x20:4");
        (await _app.Engine.GetStatusAsync()).Stats.Misses.ShouldBe(0, string.Join("\n", _app.Log));
        _app.Log.ShouldNotContain(line => line.Contains("Learned read"));
    }

    /// <summary>Logs in through the form and waits until the engine evaluates the game's frames.</summary>
    private async Task LogInAndWaitForTheGameAsync()
    {
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();
    }

    /// <summary>A plain entry of the plan delivers the byte at this DS address.</summary>
    private static bool Reads(WatchPlan plan, uint dsAddress) =>
        plan.Entries.Any(e => !e.Relative && dsAddress >= e.Address && dsAddress < e.Address + (uint)e.Size);
}
