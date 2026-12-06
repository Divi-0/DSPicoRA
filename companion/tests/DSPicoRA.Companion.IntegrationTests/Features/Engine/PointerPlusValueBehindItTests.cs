using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Engine;

/// <summary>
/// A pointer picked from a table plus a value behind that same pointer (<see cref="TestSets.PointerPlusValueBehindIt"/>,
/// Pokémon SoulSilver's Pokéathlon leaderboards): the stub sets the pointer up with the table's index, then reads the
/// value behind it as the next index.
/// </summary>
public class PointerPlusValueBehindItTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public PointerPlusValueBehindItTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.PointerPlusValueBehindIt(_server.Url))
            .GivenUnlockAccepted(504);
        _app = new CompanionHarness(_server);
        // S = 0x02002000; index 1 picks P = 0x02004100 from the table at 0x02003000; Q = 0x02005000; the value behind Q
        // is 0x20, so the byte is at 0x02005228
        _app.Ds.Write32(0x02001000, 0x02002000);
        _app.Ds.Write32(0x02002004, 0x02003000);
        _app.Ds.Write8(0x02002008, 1);
        _app.Ds.Write32(0x02003004, 0x02004100);
        _app.Ds.Write32(0x02004118, 0x02005000);
        _app.Ds.Write32(0x02005210, 0x20);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenAStubWithIndexedPointers_WhenTheGameLoads_ThenNothingIsUnsupported()
    {
        // Arrange: (constructor)

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitForRunningGame();
        _app.Status!.Plan.ShouldNotBeNull().Unsupported.ShouldBeEmpty();
    }

    [AvaloniaFact]
    public async Task GivenTheByteThePointerAndItsValuePick_WhenItMatches_ThenTheAchievementUnlocksWithoutMisses()
    {
        // Arrange
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();

        // Act
        _app.Ds.Write8(0x02005228, 3);

        // Assert
        await _app.WaitForUnlockRequest(504, hardcore: false);
        (await _app.Engine.GetStatusAsync()).Stats.Misses.ShouldBe(0, string.Join("\n", _app.Log));
    }

    [AvaloniaFact]
    public async Task GivenAnotherByteMatchesAlready_WhenTheGameChangesTheValueBehindThePointer_ThenTheAchievementUnlocks()
    {
        // Arrange: the byte at value 0x40 holds it, the value is still 0x20
        _app.Ds.Write8(0x02005248, 3);
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();

        // Act
        _app.Ds.Write32(0x02005210, 0x40);

        // Assert
        await _app.WaitForUnlockRequest(504, hardcore: false);
    }
}
