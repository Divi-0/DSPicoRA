using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;
using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.IntegrationTests.Features.Engine;

/// <summary>
/// A set too big for one packet (<see cref="TestSets.GuardedFlagAmongMany"/>), on a window with time for one group after
/// group 0: each achievement has all its reads in one group and is evaluated when that group arrives, with that group's
/// last sample as the frame before. Values read in different frames never meet in one evaluation.
/// </summary>
public class CoherentGroupTests : IDisposable
{
    private const uint State = 0x02000020, Flag = 0x02009000, Held = 0x02009100;
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public CoherentGroupTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.GuardedFlagAmongMany(_server.Url, fillers: 150))
            .GivenUnlockAccepted(601)
            .GivenUnlockAccepted(602);
        _app = new CompanionHarness(_server);
        _app.Ds.GroupsPerTick = 1;
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenASetOfSeveralGroups_WhenTheGameLoads_ThenEachAchievementIsEvaluatedWithItsOwnGroup()
    {
        // Arrange: (constructor)

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitForRunningGame();
        var plan = _app.Status!.Plan.ShouldNotBeNull();
        plan.EvaluatesByGroup.ShouldBeTrue();
        plan.GroupCount.ShouldBeGreaterThan(2);
        plan.UnitGroups.ShouldContain(u => u.Kind == RcUnitKind.Achievement && u.Id == 601 && u.Group > 0);
    }

    [AvaloniaFact]
    public async Task GivenTheStateAndTheFlag_WhenASaveLoadSetsBothInOneFrame_ThenNothingUnlocks()
    {
        // Arrange
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();

        // Act
        _app.Ds.InOneFrame(() =>
        {
            _app.Ds.Write32(State, 1);
            _app.Ds.Write32(Flag, 1);
        });

        // Assert: each group came round many times since
        await _app.WaitForFrames(60);
        _server.Calls("awardachievement").ShouldBeEmpty(string.Join("\n", _app.Log));
    }

    [AvaloniaFact]
    public async Task GivenTheGameIsInProgress_WhenTheFlagSetsLater_ThenTheAchievementUnlocks()
    {
        // Arrange
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();
        _app.Ds.Write32(State, 1);
        await _app.WaitForFrames(30);

        // Act
        _app.Ds.Write32(Flag, 1);

        // Assert
        await _app.WaitForUnlockRequest(601, hardcore: false);
    }

    [AvaloniaFact]
    public async Task GivenAHitTargetOf120Frames_WhenTheValueHoldsInARotatingGroup_ThenItUnlocksAfterAbout120Frames()
    {
        // Arrange
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();
        uint start = 0;

        // Act
        _app.Ds.InOneFrame(() =>
        {
            _app.Ds.Write32(Held, 1);
            start = _app.Ds.VBlank;
        });

        // Assert: its group comes every other frame, and each sample counts the frames since the one before
        await _app.WaitForUnlockRequest(602, hardcore: false);
        (_app.Ds.VBlank - start).ShouldBeInRange(118u, 180u);
    }
}
