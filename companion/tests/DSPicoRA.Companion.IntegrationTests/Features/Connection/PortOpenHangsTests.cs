using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.Features.Engine;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Connection;

/// <summary>
/// The DS is off but the cart stays on USB (the cable powers it): the port is there, but opening it hangs until the
/// cable comes out, because nothing on the cart answers. The open runs off the engine thread, so the companion still
/// logs in, and it connects once the open returns (seen on hardware 2026-12-04: the login spun until the cable was out).
/// </summary>
public class PortOpenHangsTests : IDisposable
{
    // xunit builds the class for every test: each test gets its own server, which takes the login and has the game,
    // and its own companion whose port open hangs until the test lets it through
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public PortOpenHangsTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.TwoAchievements(_server.Url));
        _app = new CompanionHarness(_server, portOpen: PortOpen.Hangs);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenThePortOpenHangs_WhenTheUserLogsIn_ThenTheLoginCompletes()
    {
        // Arrange: the port's open hangs (constructor)

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitForText("tester");
        _app.ShowsText("Not logged in").ShouldBeFalse();
        _app.Status!.State.ShouldBe(EngineState.WaitingForDs);
    }

    [AvaloniaFact]
    public async Task GivenALoginWhileThePortOpenHung_WhenTheOpenReturns_ThenTheGameRuns()
    {
        // Arrange
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForText("tester");

        // Act: the cart answers again (the DS is on)
        _app.LetThePortOpen();

        // Assert
        await _app.WaitForRunningGame();
    }
}
