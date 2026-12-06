using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Engine;

/// <summary>
/// VBlanks in which the stub can't send, because the game's ARM9 has the card slot while it loads
/// (<see cref="SimulatedDs.LoseTheBusFor"/>): the stub records group 0 of each and sends the records later, and the
/// companion evaluates them as the frames they were, as an emulator evaluates every frame
/// (<see cref="TestSets.OneFrameFlag"/>).
/// </summary>
public class BacklogTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public BacklogTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.OneFrameFlag(_server.Url))
            .GivenUnlockAccepted(701);
        _app = new CompanionHarness(_server);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenAFlagSetForOneFrameTheStubCouldntSend_WhenItsRecordArrives_ThenTheAchievementUnlocks()
    {
        // Arrange
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();

        // Act: the flag is 1 in the second of three VBlanks without the bus only
        _app.Ds.LoseTheBusFor(
            () => { },
            () => _app.Ds.Write8(0x02000060, 1),
            () => _app.Ds.Write8(0x02000060, 0));

        // Assert
        await _app.WaitForUnlockRequest(701, hardcore: false);
        _app.Ds.BacklogRecordsSent.ShouldBe(3);
    }

    [AvaloniaFact]
    public async Task GivenTheGameIsRunning_WhenTheListGoesToTheDs_ThenItAsksForTheBacklog()
    {
        // Arrange: the stub has the backlog (constructor)

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitForRunningGame();
        _app.Log.ShouldContain(line => line.Contains("backlog on"));
    }
}
