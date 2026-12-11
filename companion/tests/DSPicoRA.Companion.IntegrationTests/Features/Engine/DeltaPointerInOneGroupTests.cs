using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Engine;

/// <summary>
/// Reads behind a pointer's delta in a list of one group (<see cref="TestSets.DeltaPointer"/> without fillers), evaluated
/// once per frame: the first sample after a game start primes every value, as each group's does in a longer list.
/// </summary>
public class DeltaPointerInOneGroupTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public DeltaPointerInOneGroupTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.DeltaPointer(_server.Url, fillers: 0))
            .GivenUnlockAccepted(951);
        _app = new CompanionHarness(_server);
        // P = 0x02010000; the inner pointer at P + 0x20 is 0x02020000
        _app.Ds.Write32(0x02001000, 0x02010000);
        _app.Ds.Write32(0x02010020, 0x02020000);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenAPointerReadWithItsDelta_WhenTheGameStarts_ThenNothingMisses()
    {
        // Arrange: (constructor)

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitForRunningGame();
        _app.Status!.Plan.ShouldNotBeNull().GroupCount.ShouldBe(1);
        await _app.WaitForFrames(120);
        (await _app.Engine.GetStatusAsync()).Stats.Misses.ShouldBe(0, string.Join("\n", _app.Log));
    }

    [AvaloniaFact]
    public async Task GivenTheGameRuns_WhenTheByteBehindTheDeltaPointerBecomes5_ThenTheAchievementUnlocks()
    {
        // Arrange
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();

        // Act
        _app.Ds.Write8(0x02010010, 5);

        // Assert
        await _app.WaitForUnlockRequest(951, hardcore: false);
    }
}
