using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Account;

/// <summary>A start with a kept login that the server takes: logged in without the form, the waiting game loads.</summary>
public class SavedLoginTests : IDisposable
{
    private const string Token = "tok-saved-456";

    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public SavedLoginTests()
    {
        _server = new RaServerMock();
        _server
            .GivenTokenLogin("tester", Token, softcoreScore: 9)
            .GivenGame(CompanionHarness.Hash, TestSets.TwoAchievements(_server.Url));
        _app = new CompanionHarness(_server, savedLogin: ("tester", Token));
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenAKeptLogin_WhenTheCompanionStarts_ThenItLogsInWithTheTokenAndTheGameLoads()
    {
        // Arrange: a kept login for tester in the store, the DS running a game (constructor)

        // Act: the start (constructor)

        // Assert
        await _app.WaitForRunningGame();
        _app.ShowsText("9 Casual points").ShouldBeTrue();
        var login = _server.Calls("login2").ShouldHaveSingleItem();
        login.Form["u"].ShouldBe("tester");
        login.Form["t"].ShouldBe(Token);
        login.Form["p"].ShouldBeNull();
        _app.SettingsAndLogText.ShouldNotContain(Token);
    }

    [AvaloniaFact]
    public async Task GivenAKeptLogin_WhenTheCompanionStarts_ThenTheFormNeverShows()
    {
        // Arrange: a kept login for tester in the store (constructor)
        bool formShown = false;
        _app.ViewModel.Account.PropertyChanged += (_, _) => formShown |= _app.ViewModel.Account.ShowLoginForm;

        // Act: the start (constructor)

        // Assert
        await _app.WaitFor(() => _app.ViewModel.Account.IsLoggedIn, "the login");
        formShown.ShouldBeFalse();
        _app.ViewModel.Account.ShowLoginForm.ShouldBeFalse();
    }
}
