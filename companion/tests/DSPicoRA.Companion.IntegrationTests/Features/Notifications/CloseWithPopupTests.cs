using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.Features.Notifications;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Notifications;

/// <summary>
/// Popups are windows of their own in the corner of the screen. Closing the main window takes them along, and a popup
/// that closes or is asked for after the main window went never touches the closed window.
/// </summary>
public class CloseWithPopupTests : IDisposable
{
    private static readonly ToastModel Popup = new(ToastKind.Notice, "Notice", "Server message", null, null);

    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public CloseWithPopupTests()
    {
        _server = new RaServerMock();
        _server.GivenLogin("tester", "secret");
        _app = new CompanionHarness(_server);
        // the harness keeps popups off the headless screen; these tests need them
        _app.Window.ShowToasts = true;
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public void GivenAnOpenPopup_WhenTheWindowCloses_ThenThePopupClosesToo()
    {
        // Arrange
        _app.Window.ShowToast(Popup);
        var popup = _app.Window.OpenToasts.Single();

        // Act
        _app.Window.Close();

        // Assert
        popup.IsVisible.ShouldBeFalse();
        _app.Window.OpenToasts.ShouldBeEmpty();
    }

    [AvaloniaFact]
    public void GivenTheWindowClosed_WhenAPopupIsAskedFor_ThenNoneOpens()
    {
        // Arrange
        _app.Window.Close();

        // Act
        _app.Window.ShowToast(Popup);

        // Assert
        _app.Window.OpenToasts.ShouldBeEmpty();
    }
}
