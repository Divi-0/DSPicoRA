using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.Features.Engine;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Engine;

/// <summary>A set with more watch entries than even a long list holds: an error, and the port stays open.</summary>
public class OversizedLongListTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public OversizedLongListTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.ManyChainReads(_server.Url, reads: 700, spacing: 512));
        _app = new CompanionHarness(_server);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenASetThatNeedsMoreEntriesThanTheStubHolds_WhenItLoads_ThenTheErrorShowsAndThePortStaysOpen()
    {
        // Arrange: 700 chain reads 512 bytes apart, farther than any gap the planner closes (constructor)

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitForStatus(s => s.State == EngineState.Error &&
                                      s.Message.Contains($"but the DS can send only {SimulatedDs.MaxEntries}"),
            "the too-many-reads error");
        _app.Log.Count(line => line.Contains(" Connected to ")).ShouldBe(1);
    }
}
