using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.Features.Engine;
using DSPicoRA.Companion.Features.Notifications;
using DSPicoRA.Companion.IntegrationTests.Support;
using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.IntegrationTests.Features.Mode;

/// <summary>
/// RA's mode rules, through the mode switch at the top of the window: saved Hardcore starts with a fresh game;
/// Casual applies at once, also mid-game; Hardcore chosen mid-game waits for the game's restart and the game stays Casual
/// until then. The default mode is in DefaultModeTests.
/// </summary>
public class HardcoreModeTests : IDisposable
{
    // xunit builds the class for every test: each test gets its own server, which takes the login, has the game
    // (TestSets.PointerChains with the server's "Unknown Emulator" notice) and takes every unlock, and its own companion
    // with Hardcore saved, the DS's pointers in place and the game started fresh
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public HardcoreModeTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.WithUnknownEmulatorNotice(TestSets.PointerChains(_server.Url)))
            .GivenUnlockAccepted(101)
            .GivenUnlockAccepted(102)
            .GivenUnlockAccepted(104);
        _app = new CompanionHarness(_server, hardcore: true);
        _app.Ds.Write32(0x02001000, 0x02100000);
        _app.Ds.Write32(0x02100020, 0x02200000);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenSavedHardcore_WhenAGameStartsFresh_ThenItPlaysInHardcore()
    {
        // Arrange: Hardcore in the settings file, the DS starts the game while the companion watches (constructor)

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitForRunningGame();
        _app.Status!.HardcoreActive.ShouldBeTrue();
        _app.ModeText.ShouldBe("Hardcore");
        _app.ModeControl.SelectedIndex.ShouldBe(1);
    }

    [AvaloniaFact]
    public async Task GivenSavedHardcore_WhenAGameRuns_ThenNowPlayingShowsTheLeaderboardBox()
    {
        // Arrange: Hardcore in the settings file, where leaderboards run (constructor)

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitForRunningGame();
        _app.ShowsText("Leaderboard").ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task GivenTheServersUnknownEmulatorNotice_WhenTheGameStarts_ThenItShowsAsANoticeAndIsNeitherSentNorListed()
    {
        // Arrange: the set carries the notice (constructor)

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert: rc_client "unlocks" it at once, as on hardware 2026-12-02
        await _app.WaitFor(() => _app.Toasts.Any(t => t.Kind == ToastKind.Notice), "the notice popup");
        _app.Toasts.ShouldContain(t => t.Kind == ToastKind.Notice && t.Title == "Warning: Unknown Emulator");
        _app.Toasts.ShouldNotContain(t => t.Kind == ToastKind.Unlock);
        _server.UnlockModes(RcAchievement.WarningId).ShouldBeEmpty();
        (await _app.Engine.GetAchievementsAsync()).Select(a => a.Id).Order().ShouldBe([101u, 102u, 103u, 104u]);
        _app.TextsWhere(t => t.StartsWith("In Hardcore: 0 of 4 achievements")).ShouldNotBeEmpty();
    }

    [AvaloniaFact]
    public async Task GivenAFreshHardcoreGame_WhenAnAchievementTriggers_ThenItUnlocksInHardcore()
    {
        // Arrange
        await StartTheGameAsync();

        // Act
        Trigger(101);

        // Assert
        await _app.WaitForUnlockRequest(101, hardcore: true);
    }

    [AvaloniaFact]
    public async Task GivenAHardcoreGame_WhenSwitchingToCasual_ThenCasualAppliesAtOnceAndIsSaved()
    {
        // Arrange
        await StartTheGameAsync();

        // Act
        _app.Click(_app.CasualSegment);

        // Assert
        await _app.WaitForStatus(s => !s.Hardcore, "Casual in the engine");
        _app.Status!.HardcorePending.ShouldBeFalse();
        _app.ModeText.ShouldBe("Casual");
        _app.ShowsText("Restart the game for Hardcore").ShouldBeFalse();
        _app.LoadSavedSettings().Hardcore.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task GivenCasualChosenMidGame_WhenAnAchievementTriggers_ThenItUnlocksInCasual()
    {
        // Arrange
        await StartTheGameAsync();
        await SwitchModeAsync(hardcore: false);

        // Act
        Trigger(102);

        // Assert
        await _app.WaitForUnlockRequest(102, hardcore: false);
        _server.UnlockModes(102).ShouldBe(["0"]);
    }

    [AvaloniaFact]
    public async Task GivenACasualGame_WhenSwitchingToHardcoreMidGame_ThenItWaitsForTheRestart()
    {
        // Arrange
        await StartTheGameAsync();
        await SwitchModeAsync(hardcore: false);

        // Act
        _app.Click(_app.HardcoreSegment);

        // Assert: chosen and saved, but this game stays Casual; the dialog says how to restart it
        await _app.WaitForText("Restart the game for Hardcore");
        await _app.WaitForStatus(s => s.Hardcore, "Hardcore in the engine");
        _app.Status!.HardcorePending.ShouldBeTrue();
        _app.ModeText.ShouldBe("Hardcore after restart");
        _app.LoadSavedSettings().Hardcore.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task GivenHardcorePendingMidGame_WhenAnAchievementTriggers_ThenItUnlocksInCasual()
    {
        // Arrange
        await StartTheGameAsync();
        await SwitchModeAsync(hardcore: false);
        await SwitchModeAsync(hardcore: true);

        // Act
        Trigger(104);

        // Assert
        await _app.WaitForUnlockRequest(104, hardcore: false);
        _server.UnlockModes(104).ShouldBe(["0"]);
    }

    [AvaloniaFact]
    public async Task GivenHardcorePendingAfterCasualUnlocks_WhenTheConsoleRestarts_ThenHardcoreStartsAndOnlyHardcoreUnlocksCount()
    {
        // Arrange
        await PlayInBothModesUntilHardcoreIsPendingAsync();

        // Act: the console restarts into the same game
        _app.Ds.Restart();

        // Assert: 101 (hardcore) is unlocked, 102 and 104 (Casual only) are not
        await WaitForHardcoreAfterTheRestartAsync();
        _app.ModeText.ShouldBe("Hardcore");
        var list = await _app.Engine.GetAchievementsAsync();
        list.ShouldHaveSingleItem(a => a.Id == 101).IsUnlocked.ShouldBeTrue();
        list.ShouldHaveSingleItem(a => a.Id == 102).IsUnlocked.ShouldBeFalse();
        list.ShouldHaveSingleItem(a => a.Id == 104).IsUnlocked.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task GivenARestartIntoHardcore_WhenACasualOnlyAchievementTriggersAgain_ThenItUnlocksInHardcore()
    {
        // Arrange
        await PlayInBothModesUntilHardcoreIsPendingAsync();
        _app.Ds.Restart();
        await WaitForHardcoreAfterTheRestartAsync();
        // 102's condition was still true at the reset: it waits until it was false once (rcheevos' WAITING state)
        _app.Ds.Write8(0x02100010, 0);
        await _app.WaitForFrames(10);

        // Act
        Trigger(102);

        // Assert
        await _app.WaitForUnlockRequest(102, hardcore: true);
        _server.UnlockModes(104).ShouldBe(["0"]);
    }

    [AvaloniaFact]
    public async Task GivenHardcoreAndCasualUnlocks_WhenSwitchingBackToCasual_ThenTheCasualUnlocksCountAgain()
    {
        // Arrange: 101 and 102 unlocked in hardcore, 102 and 104 in Casual
        await PlayInBothModesUntilHardcoreIsPendingAsync();
        _app.Ds.Restart();
        await WaitForHardcoreAfterTheRestartAsync();
        _app.Ds.Write8(0x02100010, 0);
        await _app.WaitForFrames(10);
        Trigger(102);
        await _app.WaitForUnlockRequest(102, hardcore: true);

        // Act
        _app.Click(_app.CasualSegment);

        // Assert
        await _app.WaitForStatus(s => !s.Hardcore, "Casual in the engine");
        var list = await _app.Engine.GetAchievementsAsync();
        list.Where(a => a.Id is 101 or 102 or 104).ShouldAllBe(a => a.IsUnlocked);
        list.ShouldHaveSingleItem(a => a.Id == 103).IsUnlocked.ShouldBeFalse();
    }

    /// <summary>Logs in through the form; the game started fresh, so it runs in Hardcore.</summary>
    private async Task StartTheGameAsync()
    {
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();
        _app.Status!.HardcoreActive.ShouldBeTrue();
    }

    /// <summary>Clicks the mode's segment, waits for the engine to take the mode, and closes the restart dialog if it shows.</summary>
    private async Task SwitchModeAsync(bool hardcore)
    {
        _app.Click(hardcore ? _app.HardcoreSegment : _app.CasualSegment);
        await _app.WaitForStatus(s => s.Hardcore == hardcore, hardcore ? "Hardcore in the engine" : "Casual in the engine");
        if (hardcore)
        {
            await _app.WaitForText("Restart the game for Hardcore");
            _app.Click(_app.Button("OK"));
        }
    }

    /// <summary>
    /// 101 unlocked in hardcore, then Casual and 102 unlocked in it, then Hardcore chosen (pending) and 104 unlocked in
    /// Casual.
    /// </summary>
    private async Task PlayInBothModesUntilHardcoreIsPendingAsync()
    {
        await StartTheGameAsync();
        Trigger(101);
        await _app.WaitForUnlockRequest(101, hardcore: true);
        await SwitchModeAsync(hardcore: false);
        Trigger(102);
        await _app.WaitForUnlockRequest(102, hardcore: false);
        await SwitchModeAsync(hardcore: true);
        Trigger(104);
        await _app.WaitForUnlockRequest(104, hardcore: false);
    }

    private Task WaitForHardcoreAfterTheRestartAsync() =>
        _app.WaitForStatus(s => s.State == EngineState.Running && s.HardcoreActive, "Hardcore after the restart");

    /// <summary>Makes an achievement's condition true on the DS (TestSets.PointerChains).</summary>
    private void Trigger(uint achievementId)
    {
        switch (achievementId)
        {
            case 101:
                _app.Ds.Write8(0x02000001, 3);
                _app.Ds.Write8(0x02000002, 7);
                break;
            case 102:
                _app.Ds.Write8(0x02100010, 5);
                break;
            case 104:
                _app.Ds.Write8(0x02000100, 1);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(achievementId));
        }
    }
}
