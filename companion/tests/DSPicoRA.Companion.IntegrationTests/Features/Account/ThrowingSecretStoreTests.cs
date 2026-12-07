using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Account;

/// <summary>The credential store throws when asked whether it works (a native library that fails to load).</summary>
public class ThrowingSecretStoreTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public ThrowingSecretStoreTests()
    {
        _server = new RaServerMock();
        _app = new CompanionHarness(_server, secretStore: new InMemorySecretStore { ProbeThrows = true });
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenTheStoreThrows_WhenTheCompanionStarts_ThenTheFormShowsWithTheBoxDisabled()
    {
        // Arrange: a store that throws (constructor)

        // Act: the start (constructor)

        // Assert
        await _app.WaitForText("Not available: The credential store didn't start");
        _app.ViewModel.Account.ShowLoginForm.ShouldBeTrue();
        _app.CheckBox("Keep me logged in").IsEnabled.ShouldBeFalse();
    }
}
