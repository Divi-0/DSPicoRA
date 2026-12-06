using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Connection;

/// <summary>
/// The serial port goes away and comes back while a game runs: the cable, or the stub dropping off the bus and coming
/// back because the PC never took a frame packet. If the game kept running (the packet numbers carry on), its achievement
/// progress stays; if the DS restarted meanwhile, it is reset as for any restart.
/// </summary>
public class PortComesBackTests : IDisposable
{
    private const uint StepAddress = 0x02000050;
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public PortComesBackTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.TwoSteps(_server.Url));
        _app = new CompanionHarness(_server);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenTheFirstStepBeforeThePortWentAwayAndCameBack_WhenTheSecondStepHappens_ThenTheAchievementUnlocks()
    {
        // Arrange
        await LogInAndTakeTheFirstStepAsync();
        _app.Ds.SimulateDisconnect("The operation was canceled.");
        await WaitForTheGameAgainAsync();

        // Act
        _app.Ds.Write8(StepAddress, 1);

        // Assert
        await _app.WaitForUnlockRequest(101, hardcore: false);
        _app.Log.ShouldNotContain(line => line.Contains("console restarted"));
    }

    [AvaloniaFact]
    public async Task GivenTheDsRestartedWhileThePortWasAway_WhenTheSecondStepHappens_ThenTheAchievementStaysLocked()
    {
        // Arrange
        await LogInAndTakeTheFirstStepAsync();
        _app.Ds.SimulateDisconnect("The operation was canceled.");
        _app.Ds.Restart();
        await WaitForTheGameAgainAsync();

        // Act
        _app.Ds.Write8(StepAddress, 1);

        // Assert
        await _app.WaitForFrames(30);
        _server.UnlockModes(101).ShouldBeEmpty();
    }

    private async Task LogInAndTakeTheFirstStepAsync()
    {
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();
        _app.Ds.Write8(StepAddress, 1);
        await _app.WaitForFrames(5);
        _app.Ds.Write8(StepAddress, 0);
        await _app.WaitForFrames(5);
    }

    // The port is opened again (the engine tries every second) and the watch list is back in use.
    private async Task WaitForTheGameAgainAsync()
    {
        await _app.WaitFor(() => _app.Log.Count(line => line.Contains("The DS uses the watch list")) == 2,
            "the watch list in use again");
        await _app.WaitForFrames(5);
    }
}
