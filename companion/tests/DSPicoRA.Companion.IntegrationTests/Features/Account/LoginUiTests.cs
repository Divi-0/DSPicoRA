using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;
using DSPicoRA.Companion.Shared.Protocol;
using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.IntegrationTests.Features.Account;

/// <summary>The setup strip's login form against the server: what the user types, what goes out, what the window shows.</summary>
public class LoginUiTests : IDisposable
{
    // xunit builds the class for every test: each test gets its own server, without stubs (each test says how the
    // server answers the login), and its own companion window
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public LoginUiTests()
    {
        _server = new RaServerMock();
        _app = new CompanionHarness(_server);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenTheServerTakesTheLogin_WhenLoggingInThroughTheForm_ThenTheUserShowsAndOnlyTheUsernameIsSaved()
    {
        // Arrange
        _server.GivenLogin("tester", "secret", token: "tok123", softcoreScore: 7);

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitForText("tester");
        _app.ShowsText("7 Casual points").ShouldBeTrue();
        _app.ShowsText("Not logged in").ShouldBeFalse();

        var login = _server.Calls("login2").ShouldHaveSingleItem();
        login.Form["u"].ShouldBe("tester");
        login.Form["p"].ShouldBe("secret");
        // one client identity: the client's own User-Agent, plus the DS-side build as the core part once the stub's info
        // block was read (here the DS is connected before the login, so it usually is)
        login.UserAgent.ShouldBeOneOf(RcClient.ClientUserAgent,
            RcClient.BuildUserAgent(InfoBlock.StubVersionToText(SimulatedDs.StubVersion)));

        // the username is saved, the password and the token never
        string saved = _app.SavedSettingsText;
        saved.ShouldContain("tester");
        saved.ShouldNotContain("secret");
        saved.ShouldNotContain("tok123");
        _app.ViewModel.Account.LoginPassword.ShouldBeEmpty();
    }

    [AvaloniaFact]
    public async Task GivenTheServerRejectsThePassword_WhenLoggingIn_ThenTheServersReasonShows()
    {
        // Arrange
        const string reason = "Invalid user/password combination. Please try again.";
        _server.GivenLoginRejected(reason);

        // Act
        _app.LogInThroughTheForm("tester", "wrong");

        // Assert
        await _app.WaitFor(() => _app.TextsWhere(t => t.Contains(reason)).Count > 0, "the login error");
        _app.ShowsText("Not logged in").ShouldBeTrue();
        _app.Button("Log in").IsEnabled.ShouldBeTrue();
        _app.TextBox("Password").Text.ShouldBeNullOrEmpty();
        // no game data without a login
        _server.Calls("achievementsets").ShouldBeEmpty();
    }

    [AvaloniaFact]
    public async Task GivenNoPassword_WhenClickingLogIn_ThenNothingReachesTheServer()
    {
        // Arrange
        _app.Type(_app.TextBox("RetroAchievements username"), "tester");

        // Act
        _app.Click(_app.Button("Log in"));

        // Assert
        await _app.WaitForText("Enter your RetroAchievements username and password.");
        _server.Calls().ShouldBeEmpty();
    }
}
