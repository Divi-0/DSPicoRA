using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.Features.Engine;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Mode;

/// <summary>
/// The companion opens the port while the game has been running for a long time (RA: Hardcore needs a fresh game start): Hardcore is chosen,
/// but the game plays in Casual until it is restarted on the DS.
/// </summary>
public class AlreadyRunningGameTests : IDisposable
{
    // xunit builds the class for every test: each test gets its own server, which takes the login, has the game and
    // takes its first unlock, and its own companion with Hardcore saved and a DS whose game has been running for ten
    // minutes
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public AlreadyRunningGameTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.TwoAchievements(_server.Url))
            .GivenUnlockAccepted(101);
        _app = new CompanionHarness(_server, hardcore: true, beforeStart: ds => ds.AlreadyRunning(60 * 60 * 10));
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenAGameRunningForTenMinutes_WhenItLoads_ThenHardcoreWaitsForItsRestart()
    {
        // Arrange: Hardcore chosen, the game long running (constructor)

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitForRunningGame();
        _app.Status!.Hardcore.ShouldBeTrue();
        _app.Status.HardcorePending.ShouldBeTrue();
        _app.ModeSwitchText.ShouldBe("Hardcore after restart");
    }

    [AvaloniaFact]
    public async Task GivenAGameRunningForTenMinutes_WhenAnAchievementTriggers_ThenItUnlocksInCasual()
    {
        // Arrange
        await LogInAndWaitForTheGameAsync();

        // Act
        TriggerFirstSteps();

        // Assert
        await _app.WaitForUnlockRequest(101, hardcore: false);
        _server.UnlockModes(101).ShouldBe(["0"]);
    }

    [AvaloniaFact]
    public async Task GivenAGameRunningForTenMinutes_WhenTheConsoleRestarts_ThenHardcoreStarts()
    {
        // Arrange
        await LogInAndWaitForTheGameAsync();

        // Act
        _app.Ds.Restart();

        // Assert
        await WaitForHardcoreAfterTheRestartAsync();
        _app.ModeSwitchText.ShouldBe("Hardcore");
    }

    [AvaloniaFact]
    public async Task GivenACasualUnlockBeforeTheRestart_WhenTheAchievementTriggersAgain_ThenItUnlocksInHardcore()
    {
        // Arrange
        await LogInAndWaitForTheGameAsync();
        TriggerFirstSteps();
        await _app.WaitForUnlockRequest(101, hardcore: false);
        _app.Ds.Restart();
        await WaitForHardcoreAfterTheRestartAsync();
        // the condition was still true at the reset: it waits until it was false once (rcheevos' WAITING state)
        _app.Ds.Write8(0x02000001, 0);
        await _app.WaitForFrames(10);

        // Act
        _app.Ds.Write8(0x02000001, 3);

        // Assert
        await _app.WaitForUnlockRequest(101, hardcore: true);
    }

    /// <summary>Logs in through the form and waits until the engine evaluates the game's frames.</summary>
    private async Task LogInAndWaitForTheGameAsync()
    {
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();
    }

    private Task WaitForHardcoreAfterTheRestartAsync() =>
        _app.WaitForStatus(s => s.State == EngineState.Running && s.HardcoreActive, "Hardcore after the restart");

    /// <summary>The game's first unlock: 0x02000001 = 3 and 0x02000002 = 7 (TestSets.TwoAchievements).</summary>
    private void TriggerFirstSteps()
    {
        _app.Ds.Write8(0x02000001, 3);
        _app.Ds.Write8(0x02000002, 7);
    }
}
