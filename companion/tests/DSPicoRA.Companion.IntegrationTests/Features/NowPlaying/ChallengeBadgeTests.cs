using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using DSPicoRA.Companion.Features.NowPlaying;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.NowPlaying;

/// <summary>The badges under "Challenge active" in the In progress box, one per achievement that can trigger now.</summary>
public class ChallengeBadgeTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public ChallengeBadgeTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.Challenge(_server.Url));
        _app = new CompanionHarness(_server);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenARunningGame_WhenAChallengeStarts_ThenItsBadgeLinksToItsPage()
    {
        // Arrange
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();

        // Act
        _app.Ds.Write8(0x02000070, 1);

        // Assert
        await _app.WaitForText("Challenge active");
        var link = _app.Window.GetVisualDescendants().OfType<HyperlinkButton>()
            .ShouldHaveSingleItem(h => h.IsEffectivelyVisible && h.DataContext is ChallengeViewModel);
        link.NavigateUri.ShouldBe(new Uri($"{_server.Url}/achievement/801"));
        ToolTip.GetTip(link).ShouldBe("No Hits");
    }
}
