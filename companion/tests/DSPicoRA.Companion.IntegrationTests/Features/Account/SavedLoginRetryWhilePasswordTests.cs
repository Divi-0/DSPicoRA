using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.Features.Engine;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Account;

/// <summary>A kept login that gets no answer while the user logs in with the password: the password login waits for the
/// saved one's try on its way instead of being turned away.</summary>
public class SavedLoginRetryWhilePasswordTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public SavedLoginRetryWhilePasswordTests()
    {
        _server = new RaServerMock();
        // the saved token's tries get a slow outage; the password gets through
        _server
            .GivenTokenLoginServerDown(TimeSpan.FromSeconds(2))
            .GivenLogin("tester", "secret", token: "tok-new");
        _app = new CompanionHarness(_server, savedLogin: ("tester", "tok-kept"));
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenARetryOfTheKeptLoginIsOnItsWay_WhenLoggingInWithThePassword_ThenTheLoginGoesThrough()
    {
        // Arrange: the first try failed, and a retry is waiting for the server
        await _app.WaitForText(CompanionEngine.SavedLoginRetrying);
        await _app.WaitForStatus(s => s.LoggingIn, "a retry of the saved login on its way", timeoutMs: 15000);
        _app.TextBox("RetroAchievements username").Text = ""; // the form has the saved username already

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitFor(() => _app.ViewModel.Account.IsLoggedIn, "the password login");
        _app.ViewModel.Account.LoginError.ShouldBeNull();
        _server.Calls("login2").ShouldHaveSingleItem(c => c.Form["p"] == "secret");
    }
}
