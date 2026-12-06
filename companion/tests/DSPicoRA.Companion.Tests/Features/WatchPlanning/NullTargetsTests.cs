using DSPicoRA.Companion.Features.WatchPlanning;
using DSPicoRA.Companion.Shared.Protocol;
using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.Tests.Features.WatchPlanning;

/// <summary>
/// The list that reads once what rcheevos sees behind a null pointer (<see cref="WatchPlanner.NullTargets"/>): the start
/// of RAM and the offsets the plan reads behind pointers, in the stub's groups.
/// </summary>
public class NullTargetsTests
{
    [Fact]
    public void GivenAReadBehindAPointer_WhenTheNullTargetsArePlanned_ThenTheyReadTheStartOfRamAndTheOffsetItself()
    {
        // Arrange
        var plan = WatchPlanner.Build(PointerAndByte(),
                                      new WatchPlannerOptions { Lists = Limits(maxGroups: 128) });

        // Act
        var targets = WatchPlanner.NullTargets(plan)!;

        // Assert
        targets.Entries.Where(e => e.Address < 0x02004000).Sum(e => e.Size).ShouldBe(0x4000);
        targets.Entries.ShouldContain(e => e.Address == 0x02005000 && e.Size == 1);
        targets.Entries.ShouldAllBe(e => !e.Relative);
    }

    [Fact]
    public void GivenGroupsOf480Bytes_WhenTheNullTargetsArePlanned_ThenEachGroupFitsOnePacket()
    {
        // Arrange
        var plan = WatchPlanner.Build(PointerAndByte(),
                                      new WatchPlannerOptions { Lists = Limits(maxGroups: 128) });

        // Act
        var targets = WatchPlanner.NullTargets(plan)!;

        // Assert
        targets.FitsStub.ShouldBeTrue();
        targets.Groups.ShouldAllBe(g => g.Sum(e => e.Size) <= 480);
    }

    [Fact]
    public void GivenAStubThatSendsFewGroups_WhenTheNullTargetsArePlanned_ThenTheyStopAtItsLimitWithTheStartOfRam()
    {
        // Arrange
        var plan = WatchPlanner.Build(PointerAndByte(),
                                      new WatchPlannerOptions { Lists = Limits(maxGroups: 4) });

        // Act
        var targets = WatchPlanner.NullTargets(plan)!;

        // Assert
        targets.GroupCount.ShouldBe(4);
        targets.Entries[0].Address.ShouldBe(0x02000000u);
        targets.Entries.Sum(e => e.Size).ShouldBe(4 * 480);
    }

    [Fact]
    public void GivenAStubWithoutLongLists_WhenTheNullTargetsArePlanned_ThenThereAreNone()
    {
        // Arrange
        var plan = WatchPlanner.Build(PointerAndByte());

        // Act
        var targets = WatchPlanner.NullTargets(plan);

        // Assert
        targets.ShouldBeNull();
    }

    [Fact]
    public void GivenAPlanThatFollowsNoPointer_WhenTheNullTargetsArePlanned_ThenThereAreNone()
    {
        // Arrange
        var plan = WatchPlanner.Build([new MemRef(0, false, 0x1000, RcConst.Size32, 1, -1, 0, 0, 0, -1, 0)],
                                      new WatchPlannerOptions { Lists = Limits(maxGroups: 128) });

        // Act
        var targets = WatchPlanner.NullTargets(plan);

        // Assert
        targets.ShouldBeNull();
    }

    [Fact]
    public void GivenAStubWithMaskedBases_WhenTheNullTargetsArePlanned_ThenThereAreNone()
    {
        // Arrange: the stub reads behind a null pointer itself
        var plan = WatchPlanner.Build(PointerAndByte(),
                                      new WatchPlannerOptions { Lists = Limits(maxGroups: 128), MaskedBases = true });

        // Act
        var targets = WatchPlanner.NullTargets(plan);

        // Assert
        targets.ShouldBeNull();
    }

    [Fact]
    public void GivenAStubWithMaskedBasesAndAPointerSumThePlanCantFollow_WhenTheNullTargetsArePlanned_ThenOnlyTheStartOfRamIsRead()
    {
        // Arrange: the followed chain comes live; a sum of two values (Pokémon SoulSilver's "Event Record") does not
        var memrefs = PointerAndByte();
        memrefs.Add(new MemRef(3, false, 0x2000, RcConst.Size32, 1, -1, 0, 0, 0, -1, 0));
        memrefs.Add(new MemRef(4, false, 0x2004, RcConst.Size32, 1, -1, 0, 0, 0, -1, 0));
        memrefs.Add(new MemRef(5, true, 0, RcConst.Size32, 1, 3, RcConst.OperandAddress, RcConst.OpAddAccumulator,
                               RcConst.OperandAddress, 4, 0));
        memrefs.Add(new MemRef(6, true, 0, RcConst.Size8, 1, 5, RcConst.OperandAddress, RcConst.OpIndirectRead,
                               RcConst.OperandConst, -1, 0x10));
        var plan = WatchPlanner.Build(memrefs,
                                      new WatchPlannerOptions { Lists = Limits(maxGroups: 128), MaskedBases = true });

        // Act
        var targets = WatchPlanner.NullTargets(plan)!;

        // Assert
        plan.UnfollowedPointers.ShouldBe(1);
        targets.Entries.Sum(e => e.Size).ShouldBe(0x4000);
        targets.Entries.ShouldAllBe(e => e.Address < 0x02004000);
    }

    private static ListLimits Limits(int maxGroups) =>
        new(MaxEntries: 620, MaxGroups: maxGroups, GroupPayload: 480, WindowLines: 12, TxWait: 10);

    /// <summary>The pointer at 0x1000 (masked to an RA address), a byte at its value + 0x5000.</summary>
    private static List<MemRef> PointerAndByte() =>
    [
        new(0, false, 0x1000, RcConst.Size32, 1, -1, 0, 0, 0, -1, 0),
        new(1, true, 0, RcConst.Size32, 1, 0, RcConst.OperandAddress, RcConst.OpAnd, RcConst.OperandConst, -1, 0x1FFFFFF),
        new(2, true, 0, RcConst.Size8, 1, 1, RcConst.OperandAddress, RcConst.OpIndirectRead, RcConst.OperandConst, -1, 0x5000),
    ];
}
