using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Engine;

/// <summary>
/// A pointer read with 16 bits (<see cref="TestSets.SixteenBitPointer"/>) on a stub without masked bases: it would add
/// the whole pointer, so the plan leaves the read out and says why.
/// </summary>
public class SixteenBitPointerOnOlderStubTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public SixteenBitPointerOnOlderStubTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.SixteenBitPointer(_server.Url));
        _app = new CompanionHarness(_server, maskedBases: false);
        _app.Ds.Write32(0x02000BA8, 0x02261860);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenAStubWithoutMaskedBases_WhenTheGameLoads_ThenThePointerIsReportedAsUnsupported()
    {
        // Arrange: (constructor)

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitForRunningGame();
        _app.Status!.Plan.ShouldNotBeNull().Unsupported.ShouldHaveSingleItem().ShouldContain("masked bases");
    }
}
