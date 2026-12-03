using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.Features.Notifications;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Mode;

/// <summary>
/// Until RetroAchievements approves DSPicoRA for Hardcore it refuses its Hardcore unlocks: the first switch to Hardcore
/// says so first (Hardcore stays one click away), and RA's "Unknown Emulator" notice offers Casual.
/// </summary>
public class HardcoreNoticeTests : IDisposable
{
    private const string Note = "Hardcore unlocks don't count yet";

    // xunit builds the class for every test: each test gets its own server, which takes the login and has the game with
    // the server's "Unknown Emulator" notice, and its own companion in Casual that hasn't shown the note yet
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public HardcoreNoticeTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.WithUnknownEmulatorNotice(TestSets.TwoAchievements(_server.Url)));
        _app = new CompanionHarness(_server, hardcore: false, hardcoreNoticeSeen: false);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenTheNoteNotShownYet_WhenSwitchingToHardcore_ThenTheNoteShowsAndTheModeStaysCasual()
    {
        // Arrange: Casual, the note not shown yet (constructor)

        // Act
        _app.Click(_app.ModeSwitch);

        // Assert
        await _app.WaitForText(Note);
        _app.Button("Stay in Casual").IsFocused.ShouldBeTrue();
        _app.ModeSwitch.IsChecked.ShouldBe(false);
        _app.LoadSavedSettings().Hardcore.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task GivenTheNote_WhenChoosingStayInCasual_ThenTheModeStaysCasual()
    {
        // Arrange
        await OpenTheNoteAsync();

        // Act
        _app.Click(_app.Button("Stay in Casual"));

        // Assert
        await _app.WaitFor(() => !_app.ShowsText(Note), "the note to go");
        _app.ModeSwitchText.ShouldBe("Casual");
        _app.LoadSavedSettings().Hardcore.ShouldBeFalse();
        _app.LoadSavedSettings().HardcoreNoticeSeen.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task GivenTheNote_WhenChoosingSwitchToHardcore_ThenHardcoreIsChosenAndTheNoteDoesntComeBack()
    {
        // Arrange
        await OpenTheNoteAsync();

        // Act
        _app.Click(_app.Button("Switch to Hardcore"));

        // Assert
        await _app.WaitForStatus(s => s.Hardcore, "Hardcore in the engine");
        _app.ShowsText(Note).ShouldBeFalse();
        var saved = _app.LoadSavedSettings();
        saved.Hardcore.ShouldBeTrue();
        saved.HardcoreNoticeSeen.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task GivenAHardcoreGameAndTheUnknownEmulatorNotice_WhenChoosingSwitchToCasual_ThenTheGameRunsInCasual()
    {
        // Arrange: Hardcore chosen before the game starts, the notice comes with the game
        await OpenTheNoteAsync();
        _app.Click(_app.Button("Switch to Hardcore"));
        await _app.WaitForStatus(s => s.Hardcore, "Hardcore in the engine");
        _app.Ds.Restart(); // a fresh game start, so Hardcore applies
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitFor(() => _app.Toasts.Any(t => t.Kind == ToastKind.Notice), "the notice popup");
        var notice = _app.Toasts.Single(t => t.Kind == ToastKind.Notice);

        // Act
        notice.Action.ShouldNotBeNull().Invoke();

        // Assert
        await _app.WaitForStatus(s => !s.Hardcore, "Casual in the engine");
        notice.ActionText.ShouldBe("Switch to Casual");
        notice.Title.ShouldBe("Warning: Unknown Emulator");
        notice.Sticky.ShouldBeTrue();
        _app.ModeSwitchText.ShouldBe("Casual");
    }

    private async Task OpenTheNoteAsync()
    {
        _app.Click(_app.ModeSwitch);
        await _app.WaitForText(Note);
    }
}
