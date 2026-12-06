using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;
using DSPicoRA.Companion.Shared.Protocol;
using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.IntegrationTests.Features.Engine;

/// <summary>
/// Achievements on the simulated DS through the whole pipeline: the native rcheevos library, the memref walk, the watch
/// planner (two-level pointer chains included), the stub's chain semantics, evaluation and unlock submission.
/// </summary>
public class WatchPipelineTests : IDisposable
{
    // xunit builds the class for every test: each test gets its own server, which takes the login, has the game
    // (TestSets.PointerChains) and takes every unlock, and its own companion in Casual
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public WatchPipelineTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.PointerChains(_server.Url))
            .GivenUnlockAccepted(101)
            .GivenUnlockAccepted(102)
            .GivenUnlockAccepted(103)
            .GivenUnlockAccepted(104);
        _app = new CompanionHarness(_server);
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
    public async Task GivenASetWithPointerChains_WhenTheGameLoads_ThenThePlanFollowsBothLevelsEveryFrame()
    {
        // Arrange: the set has one- and two-level chains, the DS has the pointers (constructor)

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitForRunningGame();
        var plan = _app.Status!.Plan.ShouldNotBeNull();
        plan.Unsupported.ShouldBeEmpty();
        plan.Entries.ShouldContain(e => e.ToString() == "*0x02001000:4&25");
        plan.Entries.ShouldContain(e => e.ToString() == "*+0x20:4&25");
        plan.FitsEveryFrame.ShouldBeTrue();
        _server.Calls("awardachievement").ShouldBeEmpty();
    }

    [AvaloniaFact]
    public async Task GivenASetWithTypesAndRarities_WhenTheGameLoads_ThenTheListCarriesThem()
    {
        // Arrange: 102 is a progression achievement with rarities (constructor)

        // Act
        await LogInAndWaitForTheGameAsync();

        // Assert
        var chain = (await _app.Engine.GetAchievementsAsync()).ShouldHaveSingleItem(a => a.Id == 102);
        chain.Type.ShouldBe(RcAchievement.TypeProgression);
        chain.Rarity.ShouldBe(12.5f);
        chain.RarityHardcore.ShouldBe(3.25f);
        chain.UnlockTime.ShouldBe(0);
    }

    [AvaloniaFact]
    public async Task GivenTheGameIsRunning_WhenTwoPlainBytesMatch_ThenThePlainAchievementUnlocksAndKeepsItsPlace()
    {
        // Arrange
        await LogInAndWaitForTheGameAsync();

        // Act
        _app.Ds.Write8(0x02000001, 3);
        _app.Ds.Write8(0x02000002, 7);

        // Assert
        await _app.WaitForUnlockRequest(101, hardcore: false);
        var list = await _app.Engine.GetAchievementsAsync();
        // rcheevos lists unlocked achievements after locked ones; the shim's display order is still the set's order
        list.OrderBy(a => a.Id).Select(a => a.DisplayOrder).ShouldBe([0u, 1u, 2u, 3u]);
        var plain = list.ShouldHaveSingleItem(a => a.Id == 101);
        plain.IsUnlocked.ShouldBeTrue();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        plain.UnlockTime.ShouldBeInRange(now - 120, now + 5);
    }

    [AvaloniaFact]
    public async Task GivenTheGameIsRunning_WhenTheValueBehindAPointerMatches_ThenTheOneLevelChainUnlocks()
    {
        // Arrange
        await LogInAndWaitForTheGameAsync();

        // Act
        _app.Ds.Write8(0x02100010, 5);

        // Assert
        await _app.WaitForUnlockRequest(102, hardcore: false);
    }

    [AvaloniaFact]
    public async Task GivenTheGameIsRunning_WhenTheSecondLevelPointerMovesToAMatchingValue_ThenTheTwoLevelChainUnlocks()
    {
        // Arrange
        await LogInAndWaitForTheGameAsync();

        // Act: the second level follows a pointer change in the same frame
        _app.Ds.Write16(0x02300008, 1234);
        _app.Ds.Write32(0x02100020, 0x02300000);

        // Assert
        await _app.WaitForUnlockRequest(103, hardcore: false);
        _server.UnlockModes(104).ShouldBeEmpty();
        var stats = (await _app.Engine.GetStatusAsync()).Stats;
        stats.Misses.ShouldBe(0, $"misses:\n{string.Join("\n", _app.Log)}");
    }

    [AvaloniaFact]
    public async Task GivenTheGameIsRunning_WhenAByteGoesFromZeroToOne_ThenTheDeltaAchievementUnlocks()
    {
        // Arrange
        await LogInAndWaitForTheGameAsync();

        // Act
        _app.Ds.Write8(0x02000100, 1);

        // Assert
        await _app.WaitForUnlockRequest(104, hardcore: false);
    }

    [AvaloniaFact]
    public async Task GivenTheGameIsRunning_WhenAnAchievementUnlocks_ThenEveryRequestCarriesOneClientIdentity()
    {
        // Arrange
        await LogInAndWaitForTheGameAsync();

        // Act
        _app.Ds.Write8(0x02000100, 1);

        // Assert
        await _app.WaitForUnlockRequest(104, hardcore: false);
        // one client identity on every request (RA: unique, stable User-Agent). Everything for the game carries the
        // DS-side build as the core part; the login may go out before the stub's info block was read
        var withCore = RcClient.BuildUserAgent(InfoBlock.StubVersionToText(SimulatedDs.StubVersion));
        withCore.ShouldContain($" {RcClient.CoreName}/0.1.0 ");
        var calls = _server.Calls();
        calls.ShouldNotBeEmpty();
        calls.ShouldAllBe(c => c.UserAgent == withCore || c.R == "login2" && c.UserAgent == RcClient.ClientUserAgent);
        calls.ShouldContain(c => c.R == "awardachievement");
    }

    /// <summary>Logs in through the form and waits until the engine evaluates the game's frames.</summary>
    private async Task LogInAndWaitForTheGameAsync()
    {
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();
    }
}
