using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using DSPicoRA.Companion.Features.NowPlaying;
using DSPicoRA.Companion.IntegrationTests.Support;
using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.IntegrationTests.Features.NowPlaying;

/// <summary>
/// The In progress box keeps the achievement whose progress moved last: rc_client hides its progress indicator 2 s after
/// each step, which emptied the box in the middle of a level (seen on hardware 2026-12-04). It ends when the achievement
/// unlocks or its progress falls back to 0.
/// </summary>
public class ProgressBoxTests : IDisposable
{
    // xunit builds the class for every test: each test gets its own server, which takes the login, has the game with
    // the Measured achievement 201 "Collector" (0x02000300 counts to 10) and takes its unlock, and its own companion
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;
    private volatile bool _indicatorHidden;

    public ProgressBoxTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.Leaderboards(_server.Url))
            .GivenUnlockAccepted(201);
        _app = new CompanionHarness(_server);
        _app.Engine.Notification += e => _indicatorHidden |= e.Type == RcEventType.ProgressIndicatorHide;
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenProgressInTheBox_WhenRcheevosHidesItsIndicator_ThenTheBoxKeepsTheProgress()
    {
        // Arrange
        await MoveProgressTo4Async();

        // Act: rc_client's own hide, 2 s after the step
        await _app.WaitFor(() => _indicatorHidden, "rc_client hiding its progress indicator");

        // Assert
        _app.Pump();
        _app.ShowsText("Collector").ShouldBeTrue();
        _app.TextsWhere(t => t.StartsWith("Updated ")).ShouldHaveSingleItem();
        _app.ShowsText("Nothing in progress right now.").ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task GivenProgressInTheBox_WhenTheValueFallsBackToZero_ThenTheBoxEmpties()
    {
        // Arrange
        await MoveProgressTo4Async();

        // Act: the run is lost, as a ResetIf would do; within the second the box got 4/10, which the engine must count
        // as shown, or the drop looks like no change to its once-a-second list refresh
        _app.Ds.Write8(0x02000300, 0);

        // Assert: the box and the list row both drop the 4/10
        await _app.WaitForText("Nothing in progress right now.");
        _app.TextsWhere(t => t.StartsWith("Updated ")).ShouldBeEmpty();
        _app.ShowsText("4/10").ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task GivenProgressInTheBox_WhenTheAchievementUnlocks_ThenTheBoxEmpties()
    {
        // Arrange
        await MoveProgressTo4Async();

        // Act
        _app.Ds.Write8(0x02000300, 10);

        // Assert
        await _app.WaitForUnlockRequest(201, hardcore: false);
        await _app.WaitForText("Nothing in progress right now.");
        _app.TextsWhere(t => t.StartsWith("Updated ")).ShouldBeEmpty();
    }

    [AvaloniaFact]
    public async Task GivenARunningGame_WhenAnAchievementProgresses_ThenItsBadgeAndTitleLinkToItsPage()
    {
        // Arrange: the server and the companion (constructor)

        // Act
        await MoveProgressTo4Async();

        // Assert: the box's two links, the badge's and the title's (the list's rows have their own view model)
        var links = _app.Window.GetVisualDescendants().OfType<HyperlinkButton>()
            .Where(h => h.IsEffectivelyVisible && h.DataContext is NowPlayingViewModel).ToList();
        links.Select(h => h.Content?.GetType()).ShouldBe([typeof(Image), typeof(TextBlock)]);
        links.ShouldAllBe(h => h.NavigateUri == new Uri($"{_server.Url}/achievement/201"));
    }

    /// <summary>Logs in, waits for the running game and moves Collector to 4/10, until the box shows it.</summary>
    private async Task MoveProgressTo4Async()
    {
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();
        _app.Ds.Write8(0x02000300, 4);
        await _app.WaitFor(() => _app.TextsWhere(t => t.StartsWith("Updated ")).Count == 1, "the box showing Collector's progress");
    }
}
