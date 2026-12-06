using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Connection;

/// <summary>
/// The port set by hand in Settings can't be opened (the cable came out while the companion tried): the setup strip
/// says there is no DSpico port, and the status line names the port it tried.
/// The strip used to put the port name into its sentence and read "There's no The port on this PC" without one.
/// </summary>
public class PortOpenFailsTests : IDisposable
{
    // xunit builds the class for every test: each test gets its own server, which takes the login, and its own
    // companion whose open of COM3 fails
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public PortOpenFailsTests()
    {
        _server = new RaServerMock();
        _server.GivenLogin("tester", "secret");
        _app = new CompanionHarness(_server, portOpen: PortOpen.Fails, portName: "COM3");
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenThePortSetByHandCantBeOpened_WhenTheUserIsLoggedIn_ThenTheStripSaysThereIsNoDsPicoPort()
    {
        // Arrange: COM3 is set in Settings and opening it fails (constructor)

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitForText("Can't reach the DS");
        _app.ShowsText("There's no DSpico port on this PC. Plug the DSpico's USB cable into this PC and start dspicora.nds on the DS.")
            .ShouldBeTrue();
        _app.ShowsText("COM3 isn't available").ShouldBeTrue();
    }
}
