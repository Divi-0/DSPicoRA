using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.Features.Engine;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Engine;

/// <summary>
/// On a stub without long lists, a set whose watch list has more entries than one watch block holds (63) can't be sent.
/// That is an error to show, not a port to reopen: reopening sent the same list again and failed again, once a second,
/// resetting progress each time.
/// </summary>
public class OversizedPlanTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public OversizedPlanTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.ManyChainReads(_server.Url, reads: 70));
        _app = new CompanionHarness(_server, longLists: false);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenAnOlderStubAndASetThatNeedsMoreThan63WatchEntries_WhenItLoads_ThenTheErrorShowsAndThePortStaysOpen()
    {
        // Arrange: the DS runs the game on an older stub, the server has a set with 70 chain reads behind one pointer (constructor)

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitForStatus(s => s.State == EngineState.Error && s.Message.StartsWith("This achievement set needs 71 memory reads"),
            "the too-many-reads error");
        await Task.Delay(2500); // a reconnect comes within a second
        // engine log lines start with the time of day
        _app.Log.ShouldNotContain(line => line.Contains(" Disconnected from "));
        _app.Log.Count(line => line.Contains(" Connected to ")).ShouldBe(1);
        (await _app.Engine.GetStatusAsync()).State.ShouldBe(EngineState.Error);
    }
}
