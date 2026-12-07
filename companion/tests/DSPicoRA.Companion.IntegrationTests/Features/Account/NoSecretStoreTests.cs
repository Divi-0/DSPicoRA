using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Account;

/// <summary>A system without a credential store (no Secret Service on a Linux box, say): the option isn't offered.</summary>
public class NoSecretStoreTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public NoSecretStoreTests()
    {
        _server = new RaServerMock();
        _app = new CompanionHarness(_server, secretStore: new InMemorySecretStore("No keyring service found"));
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenNoCredentialStore_WhenTheFormShows_ThenTheBoxIsDisabledAndSaysWhy()
    {
        // Arrange: a store that can't be used (constructor)

        // Act: the start (constructor)

        // Assert
        await _app.WaitForText("Not available: No keyring service found");
        var box = _app.CheckBox("Keep me logged in");
        box.IsEnabled.ShouldBeFalse();
        box.IsChecked.ShouldBe(false);
    }
}
