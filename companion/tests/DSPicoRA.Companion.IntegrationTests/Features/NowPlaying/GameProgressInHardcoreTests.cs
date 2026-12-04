using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.NowPlaying;

/// <summary>
/// The game header in Hardcore: only the hardcore unlock counts in the line and the percentage, while the bar still shows
/// the Casual-only unlock in grey, as RA's does. Casual is in GameProgressTests.
/// </summary>
public class GameProgressInHardcoreTests : IDisposable
{
    // xunit builds the class for every test: each test gets its own server, which has the game with First Steps (5
    // points) unlocked in hardcore and Coin Hoarder (10 points) in Casual only, and its own companion in Hardcore
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public GameProgressInHardcoreTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.TwoAchievements(_server.Url), casualUnlocks: [102], hardcoreUnlocks: [101]);
        _app = new CompanionHarness(_server, hardcore: true);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenAHardcoreAndACasualOnlyUnlock_WhenTheGameRunsInHardcore_ThenOnlyTheHardcoreOneCounts()
    {
        // Arrange: the earlier unlocks come with the session start (constructor)

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitFor(() => _app.TextsWhere(t => t.StartsWith("In Hardcore: 1 of 2 achievements · 5 of 15 points")).Count > 0,
            "the header's Hardcore counts");
        var game = _app.ViewModel.Game;
        game.PercentText.ShouldBe("50%");
        game.BarHardcore.ShouldBe(50);
        game.BarAll.ShouldBe(100);
    }
}
