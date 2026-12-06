using DSPicoRA.Companion.Features.WatchPlanning;
using DSPicoRA.Companion.Shared.Protocol;
using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.Tests.Features.WatchPlanning;

/// <summary>A long list of more than one group, packed so each achievement's reads all come in one group.</summary>
public class UnitPackingTests
{
    [Fact]
    public void GivenUnitsThatNeedSeveralGroups_WhenBuildingALongPlan_ThenEachUnitsReadsAllComeInItsGroup()
    {
        // Arrange: 150 achievements, each reads the shared state at 0x10 and 4 bytes of its own
        var (memrefs, units) = SharedStateAndOwnReads(150);

        // Act
        var plan = WatchPlanner.Build(memrefs, new WatchPlannerOptions { Lists = LongLists, Units = units });

        // Assert
        plan.EvaluatesByGroup.ShouldBeTrue();
        plan.GroupCount.ShouldBeGreaterThan(2);
        plan.FitsStub.ShouldBeTrue();
        foreach (var unit in units)
        {
            int group = plan.UnitGroups.Single(u => u.Id == unit.Id).Group;
            var shadow = ShadowWithGroups(plan, group);
            foreach (int i in unit.MemRefs)
                shadow.Read(memrefs[i].Address, new byte[RcConst.ReadBytes(memrefs[i].RcSize)])
                    .ShouldBe(ShadowMemory.ReadResult.Ok, $"unit {unit.Id}");
        }
    }

    [Fact]
    public void GivenSmallAndLargeUnits_WhenBuildingALongPlan_ThenGroup0HoldsTheSmallOnes()
    {
        // Arrange: units 1-150 read 4 bytes each, unit 500 one byte
        var memrefs = Enumerable.Range(0, 150).Select(i => Plain(i, (uint)(0x1000 + 64 * i), RcConst.Size32)).ToList();
        memrefs.Add(Plain(150, 0x8000, RcConst.Size8));
        var units = Enumerable.Range(0, 150).Select(i => Achievement((uint)(i + 1), i)).Append(Achievement(500, 150)).ToList();

        // Act
        var plan = WatchPlanner.Build(memrefs, new WatchPlannerOptions { Lists = LongLists, Units = units });

        // Assert: the byte, and 4-byte units up to group 0's 92 bytes
        plan.UnitGroups.Single(u => u.Id == 500).Group.ShouldBe(0);
        plan.UnitGroups.Count(u => u.Group == 0).ShouldBe(1 + (92 - 1) / 4);
        plan.Groups[0].Sum(e => e.Size).ShouldBeLessThanOrEqualTo(RaProtocol.FastPayloadMax);
    }

    [Fact]
    public void GivenAUnitThatReadsMoreThanAGroupHolds_WhenBuildingALongPlan_ThenItIsEvaluatedOnTheLastGroupOfItsRun()
    {
        // Arrange: unit 1 reads 200 × 4 bytes (800), unit 2 four bytes elsewhere
        var memrefs = Enumerable.Range(0, 200).Select(i => Plain(i, (uint)(0x1000 + 64 * i), RcConst.Size32)).ToList();
        memrefs.Add(Plain(200, 0x9000, RcConst.Size32));
        var units = new List<RcUnit> { Achievement(1, [.. Enumerable.Range(0, 200)]), Achievement(2, 200) };

        // Act
        var plan = WatchPlanner.Build(memrefs, new WatchPlannerOptions { Lists = LongLists, Units = units });

        // Assert: its run is the groups that carry its reads, right before the group it is evaluated with
        plan.SplitUnits.ShouldBe(1);
        int last = plan.UnitGroups.Single(u => u.Id == 1).Group;
        int first = Enumerable.Range(1, last).First(g => g == last || ShadowWithGroups(plan, g).Read(0x1000, new byte[4])
                                                                     == ShadowMemory.ReadResult.Ok);
        var shadow = ShadowWithGroups(plan, [.. Enumerable.Range(first, last - first + 1)]);
        for (int i = 0; i < 200; i++)
            shadow.Read(memrefs[i].Address, new byte[4]).ShouldBe(ShadowMemory.ReadResult.Ok);
        (last - first + 1).ShouldBe(2);
    }

    [Fact]
    public void GivenTwoUnitsThatReadTheSameBigTable_WhenBuildingALongPlan_ThenTheyShareOneRun()
    {
        // Arrange: units 1 and 2 both read the same 200 × 4 bytes
        var memrefs = Enumerable.Range(0, 200).Select(i => Plain(i, (uint)(0x1000 + 64 * i), RcConst.Size32)).ToList();
        var units = new List<RcUnit>
        {
            Achievement(1, [.. Enumerable.Range(0, 200)]),
            Achievement(2, [.. Enumerable.Range(0, 200)]),
        };

        // Act
        var plan = WatchPlanner.Build(memrefs, new WatchPlannerOptions { Lists = LongLists, Units = units });

        // Assert
        plan.UnitGroups.Single(u => u.Id == 1).Group.ShouldBe(plan.UnitGroups.Single(u => u.Id == 2).Group);
        plan.PayloadBytes.ShouldBeLessThan(2 * 800);
    }

    [Fact]
    public void GivenRichPresenceThatReadsWhatAnAchievementReads_WhenBuildingALongPlan_ThenOnlyItsOwnReadsAreAddedOnce()
    {
        // Arrange: rich presence reads unit 1's bytes and 0x100000
        var (memrefs, units) = SharedStateAndOwnReads(150);
        memrefs.Add(Plain(memrefs.Count, 0x100000, RcConst.Size32));
        units.Add(new RcUnit(RcUnitKind.RichPresence, 0, [units[0].MemRefs[1], memrefs.Count - 1]));

        // Act
        var plan = WatchPlanner.Build(memrefs, new WatchPlannerOptions { Lists = LongLists, Units = units });

        // Assert: evaluated with the last group, which holds its own read
        plan.UnitGroups.Single(u => u.Kind == RcUnitKind.RichPresence).Group.ShouldBe(plan.GroupCount - 1);
        plan.Groups[^1].Count(e => Covers(e, 0x100000)).ShouldBe(1);
        plan.Entries.Count(e => Covers(e, 0x100000)).ShouldBe(1);
        plan.Entries.Count(e => Covers(e, memrefs[units[0].MemRefs[1]].Address)).ShouldBe(1);
    }

    [Fact]
    public void GivenUnitsThatFitOneGroup_WhenBuildingALongPlan_ThenTheyAreEvaluatedOncePerFrame()
    {
        // Arrange
        var (memrefs, units) = SharedStateAndOwnReads(10);

        // Act
        var plan = WatchPlanner.Build(memrefs, new WatchPlannerOptions { Lists = LongLists, Units = units });

        // Assert
        plan.GroupCount.ShouldBe(1);
        plan.EvaluatesByGroup.ShouldBeFalse();
    }

    [Fact]
    public void GivenAStubWhoseEntriesOnlyHoldTheListInRotation_WhenBuildingALongPlan_ThenItRotatesAndSaysWhy()
    {
        // Arrange: the shared state comes again in every group packed by unit, once in rotation
        var (memrefs, units) = SharedStateAndOwnReads(150);
        int rotation = WatchPlanner.Build(memrefs, new WatchPlannerOptions { Lists = LongLists }).Entries.Count;
        var limits = LongLists with { MaxEntries = rotation };

        // Act
        var plan = WatchPlanner.Build(memrefs, new WatchPlannerOptions { Lists = limits, Units = units });

        // Assert
        plan.EvaluatesByGroup.ShouldBeFalse();
        plan.FitsList.ShouldBeTrue();
        plan.Notes.ShouldContain(n => n.StartsWith("packed by achievement"));
    }

    private static readonly ListLimits LongLists = new(MaxEntries: 496, MaxGroups: 128, GroupPayload: 480, WindowLines: 10,
                                                       TxWait: 10);

    /// <summary>Memref 0 is a byte at 0x10 that every unit reads; unit i (from 1) also reads 4 bytes at 0x1000 + 512·i,
    /// farther apart than any gap the planner closes.</summary>
    private static (List<MemRef> MemRefs, List<RcUnit> Units) SharedStateAndOwnReads(int count)
    {
        var memrefs = new List<MemRef> { Plain(0, 0x10, RcConst.Size8) };
        var units = new List<RcUnit>();
        for (int i = 1; i <= count; i++)
        {
            memrefs.Add(Plain(i, (uint)(0x1000 + 512 * i), RcConst.Size32));
            units.Add(Achievement((uint)i, 0, i));
        }
        return (memrefs, units);
    }

    /// <summary>A shadow that knows only what these groups' payloads (zeros) deliver.</summary>
    private static ShadowMemory ShadowWithGroups(WatchPlan plan, params int[] groups)
    {
        var shadow = new ShadowMemory { Tracking = true };
        foreach (int g in groups)
            plan.Apply(g, new byte[plan.Groups[g].Sum(e => e.Size)], shadow);
        return shadow;
    }

    private static bool Covers(WatchEntry e, uint raAddress) =>
        !e.Relative && !e.SetsBase && e.Address <= ShadowMemory.DsRamBase + raAddress &&
        ShadowMemory.DsRamBase + raAddress < e.Address + (uint)e.Size;

    private static RcUnit Achievement(uint id, params int[] memrefs) => new(RcUnitKind.Achievement, id, memrefs);

    /// <summary>A read at <paramref name="address"/>, an offset into main RAM as rcheevos sees it (0 is 0x02000000).</summary>
    private static MemRef Plain(int index, uint address, int rcSize) =>
        new(index, false, address, rcSize, 1, -1, 0, 0, 0, -1, 0);
}
