using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Account;

/// <summary>A kept login for one user, then a login as another: the first one's entry goes.</summary>
public class SavedLoginOtherUserTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public SavedLoginOtherUserTests()
    {
        _server = new RaServerMock();
        // the old user's kept login gets no answer it can use (the start keeps it and shows the form); the new user's
        // password works
        _server.GivenLogin("newuser", "secret", token: "tok-new");
        _app = new CompanionHarness(_server, savedLogin: ("olduser", "tok-old"));
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenAKeptLoginForAnotherUser_WhenLoggingInWithTheBoxTicked_ThenOnlyTheNewLoginIsKept()
    {
        // Arrange
        await _app.WaitFor(() => _app.ViewModel.Account.ShowLoginForm, "the login form");
        _app.TextBox("RetroAchievements username").Text = "";

        // Act
        _app.LogInThroughTheForm("newuser", "secret");

        // Assert
        await _app.WaitFor(() => _app.SecretStore.Entries.ContainsKey(_app.LoginKey("newuser")), "the new login in the store");
        _app.SecretStore.Entries.Keys.ShouldBe([_app.LoginKey("newuser")]);
    }
}
