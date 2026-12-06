using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Engine;

/// <summary>
/// A pointer table that is still null (<see cref="TestSets.IndexedPointers"/>): rcheevos then reads the null pointer
/// plus index × 4, low in RAM where the game's code begins. Those bytes are read once when the game loads, so the reads
/// are neither misses nor learned as plain reads (on hardware, learning them pushed SoulSilver's list over the stub's
/// entries).
/// </summary>
public class NullPointerReadsTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public NullPointerReadsTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.IndexedPointers(_server.Url));
        _app = new CompanionHarness(_server);
        // S = 0x02002000 with index 5, but the table pointer at S + 4 is still 0: rcheevos reads 0 + 5 × 4 = 0x14
        _app.Ds.Write32(0x02001000, 0x02002000);
        _app.Ds.Write8(0x02002008, 5);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenANullTablePointer_WhenTheGameRunsPastALearningRound_ThenItsReadsComeFromTheBytesReadOnce()
    {
        // Arrange
        _app.LogInThroughTheForm("tester", "secret");

        // Act: misses are learned every 2 s
        await _app.WaitForRunningGame();
        await _app.WaitForFrames(200);

        // Assert
        (await _app.Engine.GetStatusAsync()).Stats.Misses.ShouldBe(0, string.Join("\n", _app.Log));
        _app.Log.ShouldNotContain(line => line.Contains("Learned read"));
    }
}
