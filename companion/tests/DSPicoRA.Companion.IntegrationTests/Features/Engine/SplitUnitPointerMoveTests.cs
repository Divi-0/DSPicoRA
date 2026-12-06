using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;
using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.IntegrationTests.Features.Engine;

/// <summary>
/// An achievement whose reads behind a pointer come in two groups (<see cref="TestSets.SplitUnitBehindAPointer"/>),
/// evaluated when the second arrives. When the pointer moves between the two samples, the second follows the new
/// pointer to bytes only the first group reads, and that read the old place: that sample is dropped, not evaluated with
/// bytes that never came (Pokémon SoulSilver at a battle start on hardware, 2026-12-06).
/// </summary>
public class SplitUnitPointerMoveTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public SplitUnitPointerMoveTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.SplitUnitBehindAPointer(_server.Url, fillers: 150))
            .GivenUnlockAccepted(902);
        _app = new CompanionHarness(_server);
        _app.Ds.GroupsPerTick = 1;
        // P = 0x02002000; the new place 0x02003000 holds both 7s
        _app.Ds.Write32(0x02001000, 0x02002000);
        _app.Ds.Write8(0x02003010, 7);
        _app.Ds.Write8(0x0200323C, 7);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenASetOfSeveralGroups_WhenTheGameLoads_ThenTheWideAchievementReadsInMoreThanOneGroup()
    {
        // Arrange: (constructor)

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert: the shape the other test needs
        await _app.WaitForRunningGame();
        var plan = _app.Status!.Plan.ShouldNotBeNull();
        plan.SplitUnits.ShouldBe(1);
        plan.UnitGroups.ShouldContain(u => u.Kind == RcUnitKind.Achievement && u.Id == 902 && u.Group > 1);
    }

    [AvaloniaFact]
    public async Task GivenThePointerMovesBetweenTheTwoSamples_WhenTheSecondArrives_ThenItIsDroppedAndTheNextUnlocks()
    {
        // Arrange: evaluated a few rounds first (at the old place it is false, so it can unlock later)
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();
        await _app.WaitForFrames(30);
        int evaluatedIn = _app.Status!.Plan!.UnitGroups.Single(u => u.Kind == RcUnitKind.Achievement && u.Id == 902).Group;
        bool moved = false;

        // Act: right after the first of its two groups went out
        _app.Ds.FrameReceived += f =>
        {
            if (f.Group != evaluatedIn - 1 || moved)
                return;
            moved = true;
            _app.Ds.Write32(0x02001000, 0x02003000);
        };

        // Assert
        await _app.WaitForUnlockRequest(902, hardcore: false);
        await _app.WaitForFrames(120);
        (await _app.Engine.GetStatusAsync()).Stats.Misses.ShouldBe(0, string.Join("\n", _app.Log));
    }
}
