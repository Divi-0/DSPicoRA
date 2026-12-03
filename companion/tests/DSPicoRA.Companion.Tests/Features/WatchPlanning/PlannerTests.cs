using DSPicoRA.Companion.Features.WatchPlanning;
using DSPicoRA.Companion.Shared.Protocol;
using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.Tests.Features.WatchPlanning;

public class PlannerTests
{
    [Fact]
    public void GivenAdjacentReadsAndAPointerChain_WhenBuildingThePlan_ThenReadsMergeAndThePointerRootIsReadOnce()
    {
        // Arrange
        var memrefs = new List<MemRef>
        {
            Plain(0, 0x0100, RcConst.Size8), Plain(1, 0x0101, RcConst.Size8), Plain(2, 0x0102, RcConst.Size16),
            Plain(3, 0x1000, RcConst.Size32),            // pointer
            Mask(4, 3, 0x1FFFFFF),
            Indirect(5, 4, 0x10, RcConst.Size8),
            Indirect(6, 4, 0x11, RcConst.Size8),           // merges with 0x10
            Indirect(7, 4, 0x20, RcConst.Size32),          // second level pointer
            Mask(8, 7, 0x1FFFFFF),
            Indirect(9, 8, 0x08, RcConst.Size16),
        };

        // Act
        var plan = WatchPlanner.Build(memrefs);

        // Assert
        plan.Entries.Select(e => e.ToString()).ShouldBe(
        [
            "0x02000100:4",
            "*0x02001000:4", "+0x10:2", "*+0x20:4", "+0x8:2",
        ]);
        plan.Unsupported.ShouldBeEmpty();
        plan.ChainRoots.ShouldBe(1);
        plan.FitsEveryFrame.ShouldBeTrue();
    }

    [Fact]
    public void GivenTwoSubtreesOnOnePointer_WhenBuildingThePlan_ThenEachSubtreeRebuildsTheBase()
    {
        // Arrange
        var memrefs = new List<MemRef>
        {
            Plain(0, 0x1000, RcConst.Size32), Mask(1, 0, 0x1FFFFFF),
            Indirect(2, 1, 0x20, RcConst.Size32), Mask(3, 2, 0x1FFFFFF), Indirect(4, 3, 0x4, RcConst.Size8),
            Indirect(5, 1, 0x30, RcConst.Size32), Mask(6, 5, 0x1FFFFFF), Indirect(7, 6, 0x8, RcConst.Size8),
        };

        // Act
        var plan = WatchPlanner.Build(memrefs);

        // Assert
        plan.Entries.Select(e => e.ToString())
            .ShouldBe(["*0x02001000:4", "*+0x20:4", "+0x4:1", "*0x02001000:4", "*+0x30:4", "+0x8:1"]);
    }

    [Fact]
    public void GivenUnfollowablePointerMathAndADtcmRead_WhenBuildingThePlan_ThenTheyAreReportedAsUnsupported()
    {
        // Arrange
        var memrefs = new List<MemRef>
        {
            Plain(0, 0x1000, RcConst.Size32),
            new(1, true, 0, RcConst.Size32, 1, 0, RcConst.OperandAddress, RcConst.OpMult, RcConst.OperandConst, -1, 4),
            Indirect(2, 1, 0x10, RcConst.Size8),
            Plain(3, 0x1000010, RcConst.Size8), // DTCM
            Plain(4, 0x2000, RcConst.Size16),   // pointer read with 16 bits
            Indirect(5, 4, 0x4, RcConst.Size8),
        };

        // Act
        var plan = WatchPlanner.Build(memrefs);

        // Assert
        plan.Unsupported.Count.ShouldBe(3);
        plan.Unsupported.ShouldContain(u => u.Contains("DTCM"));
        plan.Unsupported.ShouldContain(u => u.Contains("operator 7"));
    }

    [Fact]
    public void GivenMoreReadsThanTheEntryLimit_WhenBuildingThePlan_ThenTheyAreMergedIntoTheLimit()
    {
        // Arrange
        var memrefs = Enumerable.Range(0, 200).Select(i => Plain(i, (uint)(i * 0x20), RcConst.Size8)).ToList();

        // Act
        var plan = WatchPlanner.Build(memrefs);

        // Assert
        plan.Entries.Count.ShouldBeLessThanOrEqualTo(RaProtocol.WatchMaxEntries);
        plan.WastedBytes.ShouldBeGreaterThan(0);
        // every read is still inside some entry
        foreach (var memref in memrefs)
            plan.Entries.ShouldContain(entry => !entry.Relative && memref.Address + 0x02000000 >= entry.Address &&
                                                memref.Address + 0x02000000 < entry.Address + entry.Size);
    }

    [Fact]
    public void GivenReadsThatWouldFillExactly64Bytes_WhenBuildingThePlan_ThenThePacketLengthIsNotAMultipleOf64()
    {
        // Arrange: 32 header + 32 payload = 64
        var memrefs = new List<MemRef> { Plain(0, 0x100, RcConst.Size32) };
        for (int i = 1; i < 8; i++)
            memrefs.Add(Plain(i, 0x100u + (uint)i * 0x40, RcConst.Size32));

        // Act
        var plan = WatchPlanner.Build(memrefs);

        // Assert
        ((32 + plan.PayloadBytes) % 64).ShouldNotBe(0);
    }

    /// <summary>A read at <paramref name="address"/>, an offset into main RAM as rcheevos sees it (0 is 0x02000000).</summary>
    private static MemRef Plain(int index, uint address, int rcSize) =>
        new(index, false, address, rcSize, 1, -1, 0, 0, 0, -1, 0);

    /// <summary>A read at <paramref name="offset"/> from the pointer that memref <paramref name="parentIndex"/> gives.</summary>
    private static MemRef Indirect(int index, int parentIndex, uint offset, int rcSize) =>
        new(index, true, 0, rcSize, 1, parentIndex, RcConst.OperandAddress, RcConst.OpIndirectRead, RcConst.OperandConst,
            -1, offset);

    /// <summary>Memref <paramref name="parentIndex"/>'s value ANDed with <paramref name="mask"/>.</summary>
    private static MemRef Mask(int index, int parentIndex, uint mask) =>
        new(index, true, 0, RcConst.Size32, 1, parentIndex, RcConst.OperandAddress, RcConst.OpAnd, RcConst.OperandConst,
            -1, mask);
}
