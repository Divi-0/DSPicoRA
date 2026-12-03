using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.Features.Engine;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Connection;

/// <summary>
/// dspicora.nds first: the companion says hello to the Connect App, then the game's stub takes over the same port
/// (no second USB setup on the DS).
/// </summary>
public class ConnectAppHandOverTests : IDisposable
{
    // xunit builds the class for every test: each test gets its own server that takes the login, has the game and takes
    // its first unlock, and its own companion with the DS running the Connect App
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public ConnectAppHandOverTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.TwoAchievements(_server.Url))
            .GivenUnlockAccepted(101);
        _app = new CompanionHarness(_server, connectAppFirst: true);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenNoLogin_WhenTheConnectAppStarts_ThenItsHelloCarriesNoUser()
    {
        // Arrange: nobody is logged in (constructor)

        // Act: the Connect App starts (constructor: the DS runs it from the start)

        // Assert
        await _app.WaitFor(() => _app.Status?.State == EngineState.ConnectAppRunning && _app.Ds.HelloUser != null, "the hello");
        _app.Ds.HelloUser.ShouldBe("");
        _app.Status!.Info.ShouldBeNull();
    }

    [AvaloniaFact]
    public async Task GivenTheConnectApp_WhenLoggingIn_ThenANewHelloCarriesTheUser()
    {
        // Arrange
        await WaitForTheConnectAppAsync();

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitFor(() => _app.Ds.HelloUser == "tester", "a hello with the user");
        _app.Status!.State.ShouldBe(EngineState.ConnectAppRunning);
        _server.Calls("achievementsets").ShouldBeEmpty();
    }

    [AvaloniaFact]
    public async Task GivenALoginWhileTheConnectAppRuns_WhenTheGameTakesOverThePort_ThenTheGameLoads()
    {
        // Arrange
        await LogInWhileTheConnectAppRunsAsync();

        // Act
        _app.Ds.HandOver();

        // Assert
        await _app.WaitForText("Test Game");
        await _app.WaitForRunningGame();
        _app.Status!.Info.ShouldNotBeNull().GameCode.ShouldBe("A2LP");
        _server.Calls("achievementsets").ShouldHaveSingleItem().Form["m"].ShouldBe(CompanionHarness.Hash);
    }

    [AvaloniaFact]
    public async Task GivenTheGameTookOverThePort_WhenAnAchievementTriggers_ThenItIsAccepted()
    {
        // Arrange
        await LogInWhileTheConnectAppRunsAsync();
        _app.Ds.HandOver();
        await _app.WaitForRunningGame();

        // Act
        _app.Ds.Write8(0x02000001, 3);
        _app.Ds.Write8(0x02000002, 7);

        // Assert
        await _app.WaitForText("Accepted by RetroAchievements");
        _server.Calls("awardachievement").ShouldHaveSingleItem().Form["a"].ShouldBe("101");
    }

    /// <summary>Waits until the engine sees the Connect App and sent it its first hello.</summary>
    private Task WaitForTheConnectAppAsync() =>
        _app.WaitFor(() => _app.Status?.State == EngineState.ConnectAppRunning && _app.Ds.HelloUser != null, "the Connect App's hello");

    /// <summary>Logs in through the form while the Connect App runs, and waits for the hello that carries the user.</summary>
    private async Task LogInWhileTheConnectAppRunsAsync()
    {
        await WaitForTheConnectAppAsync();
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitFor(() => _app.Ds.HelloUser == "tester", "a hello with the user");
    }
}
