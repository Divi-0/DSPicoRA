using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;
using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.IntegrationTests.Features.Engine;

/// <summary>
/// Rich presence that reads behind a pointer of another group's achievement (<see cref="TestSets.RichPresenceBehindAPointer"/>):
/// it is evaluated with the group of its own reads, which reads the pointer again, so the pointer and what is behind
/// it come from one sample. Pokémon SoulSilver on hardware, 2026-12-06: evaluated with group 0, it followed the
/// pointer as another group had it (9 misses on every start, before that group ran once), or as another group had just
/// brought it in newer (50 misses at a battle start).
/// </summary>
public class RichPresenceBehindAPointerTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public RichPresenceBehindAPointerTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.RichPresenceBehindAPointer(_server.Url, fillers: 150));
        _app = new CompanionHarness(_server);
        _app.Ds.GroupsPerTick = 1;
        // P = 0x02002000, the byte at P + 0x20 = 42
        _app.Ds.Write32(0x02001000, 0x02002000);
        _app.Ds.Write8(0x02002020, 42);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenASetOfSeveralGroups_WhenTheGameLoads_ThenTheRichPresenceIsEvaluatedWithTheGroupOfItsReads()
    {
        // Arrange: (constructor)

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert: the shape the other test needs
        await _app.WaitForRunningGame();
        var plan = _app.Status!.Plan.ShouldNotBeNull();
        plan.UnitGroups.ShouldContain(u => u.Kind == RcUnitKind.Achievement && u.Id == 901 && u.Group > 0);
        plan.UnitGroups.ShouldContain(u => u.Kind == RcUnitKind.RichPresence && u.Group == plan.GroupCount - 1);
    }

    [AvaloniaFact]
    public async Task GivenTheRichPresenceReadsBehindThePointer_WhenTheGameStarts_ThenItShowsTheValueWithoutMisses()
    {
        // Arrange: (constructor)

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitForText("HP 42");
        await _app.WaitForFrames(120);
        (await _app.Engine.GetStatusAsync()).Stats.Misses.ShouldBe(0, string.Join("\n", _app.Log));
    }

    [AvaloniaFact]
    public async Task GivenTheRichPresenceShowsTheValue_WhenThePointerMoves_ThenItFollowsWithoutMisses()
    {
        // Arrange: the new place holds 77 (a battle starting: the game points P at a new struct)
        _app.Ds.Write8(0x02003020, 77);
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForText("HP 42");
        int richPresenceGroup = _app.Status!.Plan!.GroupCount - 1;
        bool moved = false;

        // Act: right after the rich presence's group went out, so the achievement's group brings the new P first
        _app.Ds.FrameReceived += f =>
        {
            if (f.Group != richPresenceGroup || moved)
                return;
            moved = true;
            _app.Ds.Write32(0x02001000, 0x02003000);
        };

        // Assert
        await _app.WaitForText("HP 77");
        await _app.WaitForFrames(120);
        (await _app.Engine.GetStatusAsync()).Stats.Misses.ShouldBe(0, string.Join("\n", _app.Log));
    }
}
