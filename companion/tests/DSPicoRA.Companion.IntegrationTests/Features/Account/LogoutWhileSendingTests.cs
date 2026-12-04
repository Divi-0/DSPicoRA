using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;
using DSPicoRA.Companion.Shared;

namespace DSPicoRA.Companion.IntegrationTests.Features.Account;

/// <summary>
/// Logging out drops the unlocks rc_client still holds for the server: Log out asks first while one is on its way, and
/// the safe answer keeps the user logged in.
/// </summary>
public class LogoutWhileSendingTests : IDisposable
{
    private const string Question = "1 unlock hasn't reached RetroAchievements yet";

    // each test gets its own server that takes the login and has the game but never takes the first achievement's
    // unlock, and its own companion window
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public LogoutWhileSendingTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.TwoAchievements(_server.Url))
            .GivenUnlockServerDown(101);
        _app = new CompanionHarness(_server);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenNoUnlockOnItsWay_WhenLoggingOut_ThenItLogsOutAtOnce()
    {
        // Arrange
        await LogInAndWaitForTheGameAsync();
        await OpenSettingsAsync();

        // Act
        _app.Click(_app.Button("Log out"));

        // Assert
        await _app.WaitFor(() => !_app.ViewModel.Account.IsLoggedIn, "the logout");
        _app.ViewModel.Account.ShowLogoutDialog.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task GivenAnUnlockTheServerHasntTaken_WhenLoggingOut_ThenItAsksFirst()
    {
        // Arrange
        await LogInAndUnlockFirstStepsAsync();
        await OpenSettingsAsync();

        // Act
        _app.Click(_app.Button("Log out"));

        // Assert
        await _app.WaitForText(Question);
        _app.ViewModel.Account.IsLoggedIn.ShouldBeTrue();
        _app.Button("Stay logged in").IsFocused.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task GivenTheLogoutQuestion_WhenChoosingStayLoggedIn_ThenTheUserStaysLoggedIn()
    {
        // Arrange
        await LogInAndUnlockFirstStepsAsync();
        await OpenSettingsAsync();
        _app.Click(_app.Button("Log out"));
        await _app.WaitForText(Question);

        // Act
        _app.Click(_app.Button("Stay logged in"));

        // Assert
        await _app.WaitFor(() => !_app.ShowsText(Question), "the question to go");
        _app.ViewModel.Account.IsLoggedIn.ShouldBeTrue();
        _app.ViewModel.NowPlaying.UnsentUnlocks.ShouldBe(1);
    }

    [AvaloniaFact]
    public async Task GivenTheLogoutQuestion_WhenChoosingLogOutAnyway_ThenTheUserIsLoggedOut()
    {
        // Arrange
        await LogInAndUnlockFirstStepsAsync();
        await OpenSettingsAsync();
        _app.Click(_app.Button("Log out"));
        await _app.WaitForText(Question);

        // Act
        _app.Click(_app.Button("Log out anyway"));

        // Assert
        await _app.WaitFor(() => !_app.ViewModel.Account.IsLoggedIn, "the logout");
        _app.ShowsText(Question).ShouldBeFalse();
    }

    private async Task LogInAndWaitForTheGameAsync()
    {
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForText("Test Game");
        await _app.WaitForRunningGame();
    }

    /// <summary>First Steps triggers (0x02000001 = 3, 0x02000002 = 7, TestSets); the server never takes it.</summary>
    private async Task LogInAndUnlockFirstStepsAsync()
    {
        await LogInAndWaitForTheGameAsync();
        _app.Ds.Write8(0x02000001, 3);
        _app.Ds.Write8(0x02000002, 7);
        await _app.WaitFor(() => _app.ViewModel.NowPlaying.UnsentUnlocks == 1, "the unlock on its way");
    }

    /// <summary>The Settings page, where Log out is.</summary>
    private async Task OpenSettingsAsync()
    {
        _app.ViewModel.PageIndex = Pages.Settings;
        await _app.WaitForText("DS connection");
    }
}
