using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.Features.Engine;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Engine;

/// <summary>
/// A set that fails to load is tried three more times, a second apart; then the error shows and the companion sends no
/// more requests for it (the DS keeps sending frames all the while, which used to start a new load each time).
/// </summary>
public class SetLoadRetryTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public SetLoadRetryTests()
    {
        _server = new RaServerMock();
        _server.GivenLogin("tester", "secret");
        _app = new CompanionHarness(_server); // logged out: nothing loads before the test's server stubs are in
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenTheServerIsDown_WhenTheSetLoads_ThenItIsTriedFourTimesASecondApartAndTheErrorShows()
    {
        // Arrange
        _server.GivenSetServerDown(CompanionHarness.Hash);

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitForStatus(s => s.State == EngineState.Error && s.Message.StartsWith("Loading the game failed"),
            "the load error");
        await Task.Delay(2500); // the DS keeps sending frames: nothing may start another load
        var calls = _server.Calls("achievementsets");
        calls.Count.ShouldBe(4);
        calls.Zip(calls.Skip(1), (first, next) => next.At - first.At)
            .ShouldAllBe(gap => gap >= TimeSpan.FromMilliseconds(950));
    }

    [AvaloniaFact]
    public async Task GivenTheServerIsDownForTwoTries_WhenTheSetLoads_ThenTheThirdTryRunsTheGame()
    {
        // Arrange
        _server.GivenGameAfterOutages(CompanionHarness.Hash, TestSets.TwoAchievements(_server.Url), outages: 2);

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitForRunningGame();
        _server.Calls("achievementsets").Count.ShouldBe(3);
    }
}
