using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Connection;

/// <summary>
/// The DS stops sending while a game runs (switched off, lid closed), but the port stays open because the cart keeps its
/// USB power: the status row must stop saying the link is live.
/// </summary>
public class LinkLostTests : IDisposable
{
    // xunit builds the class for every test: each test gets its own server that takes the login and has the game, and
    // its own companion window with the game running on the simulated DS
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public LinkLostTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.TwoAchievements(_server.Url));
        _app = new CompanionHarness(_server);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenARunningGame_WhenTheDsStopsSending_ThenThePillSaysLinkLost()
    {
        // Arrange
        await LogInAndWaitForTheLiveLinkAsync();

        // Act
        _app.Ds.GoQuiet();

        // Assert
        await _app.WaitForText("Link lost");
        _app.TextsWhere(t => t.StartsWith("No data from the DS since ")).ShouldNotBeEmpty();
        _app.ShowsText("Link live").ShouldBeFalse();
        _app.ShowsText("Running").ShouldBeFalse();
        _app.ViewModel.Game.RichPresenceStale.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task GivenALostLink_WhenTheDsSendsAgain_ThenTheLinkIsLiveAgain()
    {
        // Arrange
        await LogInAndWaitForTheLiveLinkAsync();
        _app.Ds.GoQuiet();
        await _app.WaitForText("Link lost");

        // Act
        _app.Ds.Start();

        // Assert
        await _app.WaitForText("Link live");
        _app.ShowsText("Running").ShouldBeTrue();
        _app.ShowsText("Link lost").ShouldBeFalse();
        _app.ViewModel.Game.RichPresenceStale.ShouldBeFalse();
    }

    private async Task LogInAndWaitForTheLiveLinkAsync()
    {
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();
        await _app.WaitForText("Link live");
    }
}
