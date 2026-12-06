using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.Features.Engine;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Connection;

/// <summary>
/// Auto-detection finds the DSpico's port, but it is gone by the time it opens: Windows still listed it for a moment
/// after the port went away (the stub dropping off the bus and coming back, a cable pulled). The window keeps waiting for
/// the DS instead of flashing the "No port" error.
/// </summary>
public class DetectedPortGoneTests : IDisposable
{
    // xunit builds the class for every test: each test gets its own server, which takes the login, and its own
    // companion that finds COM3 by auto-detection and can't open it
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public DetectedPortGoneTests()
    {
        _server = new RaServerMock();
        _server.GivenLogin("tester", "secret");
        _app = new CompanionHarness(_server, portOpen: PortOpen.Fails);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenADetectedPortThatIsGoneByTheOpen_WhenTheUserIsLoggedIn_ThenThePillSaysWaitingForTheDs()
    {
        // Arrange: auto-detection returns COM3, opening it fails as for a missing port (constructor)

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitForText("Waiting for DS");
        await Task.Delay(2500); // the engine tries to open the port once a second
        _app.Pump();
        _app.ShowsText("Waiting for DS").ShouldBeTrue();
        _app.ShowsText("No port").ShouldBeFalse();
        _app.ShowsText("COM3 isn't available").ShouldBeFalse();
        (await _app.Engine.GetStatusAsync()).State.ShouldBe(EngineState.WaitingForDs);
    }

    [AvaloniaFact]
    public async Task GivenADetectedPortThatStaysGone_WhenTheEngineRetriesTheOpen_ThenTheLogSaysSoOnce()
    {
        // Arrange: auto-detection keeps returning COM3, every open fails as for a missing port (constructor)

        // Act
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForText("Waiting for DS");
        await Task.Delay(2500); // the engine tries to open the port once a second

        // Assert
        _app.Log.Count(l => l.Contains("COM3 went away before it opened")).ShouldBe(1);
    }
}
