using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Mode;

/// <summary>
/// The mode without a saved choice: Casual until RetroAchievements approves DSPicoRA for hardcore
/// (CompanionSettings.DefaultHardcore). Hardcore stays one click away.
/// </summary>
public class DefaultModeTests : IDisposable
{
    // xunit builds the class for every test: each test gets its own server, which takes the login, has the game and
    // takes its first unlock, and its own companion with no mode in the settings file and the game started fresh
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public DefaultModeTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.TwoAchievements(_server.Url))
            .GivenUnlockAccepted(101);
        _app = new CompanionHarness(_server, hardcore: null);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenNoSavedMode_WhenAGameStartsFresh_ThenItPlaysInCasual()
    {
        // Arrange: no mode in the settings file, the DS starts the game while the companion watches (constructor)

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitForRunningGame();
        _app.Status!.Hardcore.ShouldBeFalse();
        _app.Status.HardcoreActive.ShouldBeFalse();
        _app.ModeText.ShouldBe("Casual");
        _app.ModeControl.SelectedIndex.ShouldBe(0);
    }

    [AvaloniaFact]
    public async Task GivenCasual_WhenAGameRuns_ThenNowPlayingHasNoLeaderboardBox()
    {
        // Arrange: no mode in the settings file, so Casual, where no leaderboard runs (constructor)

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert: Last unlock takes the Leaderboard box's column
        await _app.WaitForRunningGame();
        _app.ShowsText("Last unlock").ShouldBeTrue();
        _app.ShowsText("Leaderboard").ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task GivenNoSavedMode_WhenAnAchievementTriggers_ThenItUnlocksInCasual()
    {
        // Arrange
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();

        // Act: the game's first unlock (TestSets.TwoAchievements)
        _app.Ds.Write8(0x02000001, 3);
        _app.Ds.Write8(0x02000002, 7);

        // Assert
        await _app.WaitForUnlockRequest(101, hardcore: false);
        _server.UnlockModes(101).ShouldBe(["0"]);
    }
}
