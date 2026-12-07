using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.Features.Engine;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Account;

/// <summary>A start with a kept login while RetroAchievements can't be reached: the login stays kept, the form usable.</summary>
public class SavedLoginOfflineTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public SavedLoginOfflineTests()
    {
        _server = new RaServerMock();
        _server.GivenLoginServerDown();
        _app = new CompanionHarness(_server, savedLogin: ("tester", "tok-kept"));
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenTheServerIsDown_WhenTheCompanionStarts_ThenTheLoginStaysKeptAndTheFormIsUsable()
    {
        // Arrange: a kept login for tester in the store, the server down (constructor)

        // Act: the start (constructor)

        // Assert
        await _app.WaitForText(CompanionEngine.SavedLoginRetrying);
        _app.SecretStore.Entries[_app.LoginKey("tester")].ShouldBe("tok-kept");
        _app.Button("Log in").IsEnabled.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task GivenTheServerIsDown_WhenTheCompanionStarts_ThenTheKeptLoginIsTriedAgain()
    {
        // Arrange: a kept login for tester in the store, the server down (constructor)

        // Act: the start (constructor)

        // Assert
        await _app.WaitFor(() => _server.Calls("login2").Count >= 2, "a second try", timeoutMs: 15000);
        _server.Calls("login2").ShouldAllBe(c => c.Form["t"] == "tok-kept");
        _app.SecretStore.Entries.Count.ShouldBe(1);
    }
}
