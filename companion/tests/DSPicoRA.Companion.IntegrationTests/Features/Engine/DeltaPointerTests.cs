using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Engine;

/// <summary>
/// Reads behind a pointer's delta in a list of several groups (<see cref="TestSets.DeltaPointer"/>). rcheevos starts
/// every value at 0, so in its first sample the delta pointer leads behind 0, where the DS sent nothing: each group's
/// first sample after a game start only primes the values (Pokémon HeartGold on hardware, 2026-12-11: 505 misses at
/// every start without it).
/// </summary>
public class DeltaPointerTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public DeltaPointerTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.DeltaPointer(_server.Url, fillers: 150))
            .GivenUnlockAccepted(951);
        _app = new CompanionHarness(_server);
        _app.Ds.GroupsPerTick = 1;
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
        _app.Status!.Plan.ShouldNotBeNull().GroupCount.ShouldBeGreaterThan(1);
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

    [AvaloniaFact]
    public async Task GivenTheGameRuns_WhenTheByteTwoDeltaPointersDeepBecomes7_ThenTheAchievementUnlocks()
    {
        // Arrange
        _server.GivenUnlockAccepted(952);
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();

        // Act
        _app.Ds.Write8(0x02020030, 7);

        // Assert
        await _app.WaitForUnlockRequest(952, hardcore: false);
    }
}
