using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Account;

/// <summary>A credential store that takes long to write (a keyring waiting for its unlock prompt): the game doesn't wait.</summary>
public class SlowStoreWriteTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public SlowStoreWriteTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret", token: "tok-new")
            .GivenGame(CompanionHarness.Hash, TestSets.TwoAchievements(_server.Url));
        _app = new CompanionHarness(_server, secretStore: new InMemorySecretStore { WriteDelay = TimeSpan.FromSeconds(10) });
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenTheStoreWritesSlowly_WhenLoggingInWithTheBoxTicked_ThenTheGameLoadsBeforeTheLoginIsStored()
    {
        // Arrange
        await _app.WaitFor(() => _app.ViewModel.Account.KeepLoggedInAvailable && _app.ShowsText("Log in to RetroAchievements"),
            "the login form with its Keep me logged in box");
        _app.Click(_app.CheckBox("Keep me logged in"));

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitForRunningGame();
        _app.SecretStore.Finished.ShouldBeEmpty();
    }
}
