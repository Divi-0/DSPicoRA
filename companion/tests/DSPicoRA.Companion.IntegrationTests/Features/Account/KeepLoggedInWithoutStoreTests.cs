using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Account;

/// <summary>"Keep me logged in" was on, but this system has no credential store any more: the login doesn't keep it,
/// and the box says so.</summary>
public class KeepLoggedInWithoutStoreTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public KeepLoggedInWithoutStoreTests()
    {
        _server = new RaServerMock();
        _server.GivenLogin("tester", "secret");
        // the settings say a login is kept; the store can't hold one
        _app = new CompanionHarness(_server, secretStore: new InMemorySecretStore("No keyring service found"),
            savedLogin: ("tester", "tok-gone"));
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenTheBoxWasOnAndNoStore_WhenLoggingIn_ThenTheBoxShowsOff()
    {
        // Arrange
        await _app.WaitFor(() => _app.ViewModel.Account.ShowLoginForm, "the login form");
        _app.TextBox("RetroAchievements username").Text = ""; // the form has the saved username already

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitFor(() => _app.ViewModel.Account.IsLoggedIn && !_app.ViewModel.Account.KeepLoggedIn,
            "the box to follow the saved choice");
        _app.LoadSavedSettings().KeepLoggedIn.ShouldBeFalse();
    }
}
