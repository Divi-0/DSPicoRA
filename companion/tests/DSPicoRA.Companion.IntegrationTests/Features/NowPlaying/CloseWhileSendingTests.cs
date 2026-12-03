using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.NowPlaying;

/// <summary>
/// rc_client keeps unlocks the server hasn't taken only in memory: closing the window while one is on its
/// way asks first, and the safe answer keeps the window open.
/// </summary>
public class CloseWhileSendingTests : IDisposable
{
    private const string Question = "1 unlock hasn't reached RetroAchievements yet";

    // xunit builds the class for every test: each test gets its own server that takes the login and has the game but
    // never takes the first achievement's unlock, and its own companion window
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public CloseWhileSendingTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.TwoAchievements(_server.Url))
            .GivenUnlockServerDown(101);
        _app = new CompanionHarness(_server);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenNoUnlockOnItsWay_WhenTheWindowCloses_ThenItCloses()
    {
        // Arrange
        await LogInAndWaitForTheGameAsync();

        // Act
        _app.Window.Close();

        // Assert
        await _app.WaitFor(() => !_app.Window.IsVisible, "the window to close");
        _app.ViewModel.ShowCloseDialog.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task GivenAnUnlockTheServerHasntTaken_WhenTheWindowCloses_ThenItAsksFirst()
    {
        // Arrange
        await LogInAndUnlockFirstStepsAsync();

        // Act
        _app.Window.Close();

        // Assert
        await _app.WaitForText(Question);
        _app.Window.IsVisible.ShouldBeTrue();
        _app.Button("Keep open").IsFocused.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task GivenTheCloseQuestion_WhenChoosingKeepOpen_ThenTheWindowStays()
    {
        // Arrange
        await LogInAndUnlockFirstStepsAsync();
        _app.Window.Close();
        await _app.WaitForText(Question);

        // Act
        _app.Click(_app.Button("Keep open"));

        // Assert
        await _app.WaitFor(() => !_app.ShowsText(Question), "the question to go");
        _app.Window.IsVisible.ShouldBeTrue();
        _app.ViewModel.NowPlaying.UnsentUnlocks.ShouldBe(1);
    }

    [AvaloniaFact]
    public async Task GivenTheCloseQuestion_WhenChoosingCloseAnyway_ThenTheWindowCloses()
    {
        // Arrange
        await LogInAndUnlockFirstStepsAsync();
        _app.Window.Close();
        await _app.WaitForText(Question);

        // Act
        _app.Click(_app.Button("Close anyway"));

        // Assert
        await _app.WaitFor(() => !_app.Window.IsVisible, "the window to close");
    }

    private async Task LogInAndWaitForTheGameAsync()
    {
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForText("Test Game");
        await _app.WaitForRunningGame();
    }

    /// <summary>First Steps triggers (0x02000001 = 3, 0x02000002 = 7, TestSets); the server never takes it.</summary>
    private async Task LogInAndUnlockFirstStepsAsync()
    {
        await LogInAndWaitForTheGameAsync();
        _app.Ds.Write8(0x02000001, 3);
        _app.Ds.Write8(0x02000002, 7);
        await _app.WaitFor(() => _app.ViewModel.NowPlaying.UnsentUnlocks == 1, "the unlock on its way");
    }
}
