using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.NowPlaying;

/// <summary>
/// The game header in Casual, as RA's own progress bar: the user's earlier hardcore unlock in gold, the Casual-only one in
/// grey after it, and both counted in the line and the percentage, since a hardcore unlock counts in Casual too.
/// Hardcore is in GameProgressInHardcoreTests.
/// </summary>
public class GameProgressTests : IDisposable
{
    // xunit builds the class for every test: each test gets its own server, which has the game with First Steps (5
    // points) unlocked in hardcore and Coin Hoarder (10 points) in Casual only, and its own companion in Casual
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public GameProgressTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.TwoAchievements(_server.Url), casualUnlocks: [102], hardcoreUnlocks: [101]);
        _app = new CompanionHarness(_server);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenAHardcoreAndACasualOnlyUnlock_WhenTheGameRunsInCasual_ThenBothCountAndTheBarSplitsThem()
    {
        // Arrange: the earlier unlocks come with the session start (constructor)

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitFor(() => _app.TextsWhere(t => t.StartsWith("In Casual: 2 of 2 achievements · 15 of 15 points")).Count > 0,
            "the header's Casual counts");
        var game = _app.ViewModel.Game;
        game.PercentText.ShouldBe("100%");
        game.BarHardcore.ShouldBe(50);
        game.BarAll.ShouldBe(100);
        game.BarTip.Split('\n').ShouldBe([
            "1 of 2 achievements unlocked in hardcore mode",
            "1 of 2 achievements unlocked in Casual mode",
            "5 of 15 points earned in hardcore mode",
            "10 of 15 points earned in Casual mode",
        ]);
    }
}
