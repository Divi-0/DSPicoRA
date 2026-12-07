using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.Features.Engine;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Account;

/// <summary>A start with a kept login the server no longer takes (it expired, or the password changed on the site).</summary>
public class ExpiredSavedLoginTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public ExpiredSavedLoginTests()
    {
        _server = new RaServerMock();
        _server.GivenTokenLoginRejected("expired_token");
        _app = new CompanionHarness(_server, savedLogin: ("tester", "tok-old"));
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenTheServerRefusesTheKeptLogin_WhenTheCompanionStarts_ThenItIsRemovedAndTheFormAsksForThePassword()
    {
        // Arrange: an expired login for tester in the store (constructor)

        // Act: the start (constructor)

        // Assert
        await _app.WaitForText(CompanionEngine.SavedLoginExpired);
        _app.SecretStore.Entries.ShouldBeEmpty();
        _app.TextBox("RetroAchievements username").Text.ShouldBe("tester");
        _app.CheckBox("Keep me logged in").IsChecked.ShouldBe(true);
        _app.Button("Log in").IsEnabled.ShouldBeTrue();
    }
}
