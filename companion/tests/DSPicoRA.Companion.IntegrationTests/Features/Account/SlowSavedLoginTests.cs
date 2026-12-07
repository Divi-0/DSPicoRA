using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Account;

/// <summary>A start with a kept login slower than the DS (a game already running): the companion reads the game while
/// the login is on its way, but the setup strip turns one ring at a time, the account's first.</summary>
public class SlowSavedLoginTests : IDisposable
{
    private const string Token = "tok-saved-456";

    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public SlowSavedLoginTests()
    {
        _server = new RaServerMock();
        _server
            .GivenTokenLogin("tester", Token, delay: TimeSpan.FromSeconds(2))
            .GivenGame(CompanionHarness.Hash, TestSets.TwoAchievements(_server.Url));
        // the port opens when the test says so: the strip is watched from before the DS comes in
        _app = new CompanionHarness(_server, savedLogin: ("tester", Token), portOpen: PortOpen.Hangs);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenAKeptLoginOnItsWay_WhenTheDsComesIn_ThenTheGameRingWaitsForTheLogin()
    {
        // Arrange: a kept login the server answers after 2 s, the port held (constructor); the strip watched
        var account = _app.ViewModel.Account;
        var setup = _app.ViewModel.Setup;
        bool bothRingsTurned = false;
        bool dsBeforeLogin = false;
        setup.PropertyChanged += (_, _) =>
        {
            bothRingsTurned |= account.Busy && setup.GameBusy;
            dsBeforeLogin |= setup.DsSeen && !account.IsLoggedIn;
        };

        // Act
        _app.LetThePortOpen();

        // Assert
        await _app.WaitForRunningGame();
        dsBeforeLogin.ShouldBeTrue(); // the game was read while the login was on its way
        bothRingsTurned.ShouldBeFalse();
    }
}
