using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Engine;

/// <summary>
/// <see cref="BacklogTests"/> with an older stub, which has no backlog: the VBlanks it can't send are lost, and so is a
/// flag set in just one of them.
/// </summary>
public class BacklogOnOlderStubTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public BacklogOnOlderStubTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.OneFrameFlag(_server.Url))
            .GivenUnlockAccepted(701);
        _app = new CompanionHarness(_server, backlog: false);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenAFlagSetForOneFrameTheStubCouldntSend_WhenTheGameRunsOn_ThenTheAchievementStaysLocked()
    {
        // Arrange
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();

        // Act
        _app.Ds.LoseTheBusFor(
            () => { },
            () => _app.Ds.Write8(0x02000060, 1),
            () => _app.Ds.Write8(0x02000060, 0));

        // Assert
        await _app.WaitForFrames(30);
        _server.Calls("awardachievement").ShouldBeEmpty();
        _app.Ds.BacklogRecordsSent.ShouldBe(0);
        _app.Log.ShouldNotContain(line => line.Contains("backlog on"));
    }
}
