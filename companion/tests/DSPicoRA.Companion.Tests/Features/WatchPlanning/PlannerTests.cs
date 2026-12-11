using System.Buffers.Binary;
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
    public void GivenMemrefsNothingEvaluates_WhenBuildingThePlan_ThenTheListLeavesThemOut()
    {
        // Arrange: an unlocked achievement's plain read and its own chain under a pointer still in use
        var memrefs = new List<MemRef>
        {
            Plain(0, 0x0100, RcConst.Size8),
            Plain(1, 0x0200, RcConst.Size8) with { InUse = false },
            Plain(2, 0x1000, RcConst.Size32), Mask(3, 2, 0x1FFFFFF),
            Indirect(4, 3, 0x10, RcConst.Size8),
            Indirect(5, 3, 0x40, RcConst.Size8) with { InUse = false },
        };

        // Act
        var plan = WatchPlanner.Build(memrefs);

        // Assert
        plan.Entries.Select(e => e.ToString()).ShouldBe(["*0x02001000:4", "+0x10:1", "0x02000100:1"]);
        plan.NotInUse.ShouldBe(2);
    }

    [Fact]
    public void GivenReadsOfEverySizeAndAlignment_WhenBuildingThePlan_ThenWordsComeFirstAndOddReadsAfterTheChains()
    {
        // Arrange: in address order a byte would push every read after it to an odd payload offset
        var memrefs = new List<MemRef>
        {
            Plain(0, 0x0101, RcConst.Size8),
            Plain(1, 0x0202, RcConst.Size16),
            Plain(2, 0x0300, RcConst.Size32),
            Plain(3, 0x0400, RcConst.Size16),
            Plain(4, 0x1000, RcConst.Size32), Mask(5, 4, 0x1FFFFFF),
            Indirect(6, 5, 0x10, RcConst.Size8),
        };

        // Act
        var plan = WatchPlanner.Build(memrefs);

        // Assert
        plan.Entries.Select(e => e.ToString()).ShouldBe(
            ["0x02000300:4", "0x02000400:2", "0x02000202:2", "*0x02001000:4", "+0x10:1", "0x02000101:1"]);
    }

    [Fact]
    public void GivenReadsBehindAPointerThatAddressOrderPutsAtOddOffsets_WhenBuildingThePlan_ThenTheWordsGoFirst()
    {
        // Arrange: in address order the byte at +0x11 would put every value after it at an odd payload offset
        var memrefs = new List<MemRef>
        {
            Plain(0, 0x1000, RcConst.Size32), Mask(1, 0, 0x1FFFFFF),
            Indirect(2, 1, 0x11, RcConst.Size8),
            Indirect(3, 1, 0x20, RcConst.Size32),
            Indirect(4, 1, 0x30, RcConst.Size16),
            Indirect(5, 1, 0x40, RcConst.Size32),
        };

        // Act
        var plan = WatchPlanner.Build(memrefs);

        // Assert
        plan.Entries.Select(e => e.ToString()).ShouldBe(
            ["*0x02001000:4", "+0x20:4", "+0x40:4", "+0x30:2", "+0x11:1"]);
    }

    [Fact]
    public void GivenReadsBehindAPointerThatStartAtAnOddOffset_WhenBuildingThePlan_ThenTheByteEvensItOutBeforeTheWord()
    {
        // Arrange: the first pointer's byte leaves the second pointer's reads starting at payload offset 9
        var memrefs = new List<MemRef>
        {
            Plain(0, 0x1000, RcConst.Size32), Mask(1, 0, 0x1FFFFFF),
            Indirect(2, 1, 0x11, RcConst.Size8),
            Plain(3, 0x2000, RcConst.Size32), Mask(4, 3, 0x1FFFFFF),
            Indirect(5, 4, 0x10, RcConst.Size32),
            Indirect(6, 4, 0x20, RcConst.Size16),
            Indirect(7, 4, 0x31, RcConst.Size8),
        };

        // Act
        var plan = WatchPlanner.Build(memrefs);

        // Assert
        plan.Entries.Select(e => e.ToString()).ShouldBe(
            ["*0x02001000:4", "+0x11:1", "*0x02002000:4", "+0x31:1", "+0x20:2", "+0x10:4"]);
    }

    [Fact]
    public void GivenAListLongerThanThePayload_WhenBuildingThePlan_ThenItsOrderStaysBecauseItDecidesWhatIsCutOff()
    {
        // Arrange: a byte, then 130 words far from it (more than 480 bytes, too many entries for one block)
        var memrefs = new List<MemRef> { Plain(0, 0x0101, RcConst.Size8) };
        for (int i = 0; i < 130; i++)
            memrefs.Add(Plain(1 + i, (uint)(0x10000 + 0x10 * i), RcConst.Size32));

        // Act
        var plan = WatchPlanner.Build(memrefs);

        // Assert
        plan.PayloadBytes.ShouldBeGreaterThan(RaProtocol.FramePayloadMax);
        plan.Entries[0].ToString().ShouldBe("0x02000101:1");
    }

    [Fact]
    public void GivenALongListOfBytesAndWords_WhenBuildingThePlan_ThenEveryGroupHasItsWordsAtWordOffsetsAndKeepsItsFlag()
    {
        // Arrange: bytes at odd addresses and words, alternating, far enough apart not to merge (600 bytes)
        var memrefs = new List<MemRef>();
        for (int i = 0; i < 120; i++)
        {
            memrefs.Add(Plain(2 * i, (uint)(0x10001 + 0x20 * i), RcConst.Size8));
            memrefs.Add(Plain(2 * i + 1, (uint)(0x10010 + 0x20 * i), RcConst.Size32));
        }

        // Act
        var plan = WatchPlanner.Build(memrefs, new WatchPlannerOptions { Lists = LongLists });

        // Assert
        plan.GroupCount.ShouldBeGreaterThan(1);
        plan.Groups[0].ShouldNotContain(e => e.StartsGroup);
        plan.Groups.Skip(1).ShouldAllBe(g => g[0].StartsGroup && g.Skip(1).All(e => !e.StartsGroup));
        foreach (var group in plan.Groups)
        {
            int offset = 0;
            foreach (var entry in group)
            {
                if (entry.Size == 4 && entry.Address % 4 == 0)
                    offset.ShouldBe(offset / 4 * 4, $"{entry} in a group of {group.Count}");
                offset += entry.Size;
            }
        }
        plan.Entries.Count(e => e.Size == 4 && e.Address != 0).ShouldBe(120);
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

    [Fact]
    public void GivenAStubWithLongListsAndReadsThatFitOnePacket_WhenBuildingThePlan_ThenItIsOneGroupWithTheSameEntries()
    {
        // Arrange
        var memrefs = new List<MemRef>
        {
            Plain(0, 0x0100, RcConst.Size16), Plain(1, 0x1000, RcConst.Size32), Mask(2, 1, 0x1FFFFFF),
            Indirect(3, 2, 0x10, RcConst.Size8),
        };

        // Act
        var plan = WatchPlanner.Build(memrefs, new WatchPlannerOptions { Lists = LongLists });

        // Assert
        plan.IsLong.ShouldBeTrue();
        plan.GroupCount.ShouldBe(1);
        plan.Entries.Select(e => e.ToString()).ShouldBe(["0x02000100:2", "*0x02001000:4", "+0x10:1"]);
        plan.Entries.ShouldNotContain(e => e.StartsGroup);
    }

    [Fact]
    public void GivenPlainReadsOfMoreThanOnePacket_WhenBuildingALongPlan_ThenAShortGroup0AndFullGroupsHoldThemAll()
    {
        // Arrange: 300 reads of 4 bytes, 32 apart: 1200 bytes that don't merge
        var memrefs = Enumerable.Range(0, 300).Select(i => Plain(i, (uint)(i * 32), RcConst.Size32)).ToList();

        // Act
        var plan = WatchPlanner.Build(memrefs, new WatchPlannerOptions { Lists = LongLists });

        // Assert: group 0 holds 92 bytes, then 476 + 476 + 156
        plan.GroupCount.ShouldBe(4);
        plan.Groups[0].Sum(e => e.Size).ShouldBeLessThanOrEqualTo(RaProtocol.FastPayloadMax);
        plan.FitsStub.ShouldBeTrue();
        plan.Groups.ShouldAllBe(g => g.Sum(e => e.Size) <= LongLists.GroupPayload &&
                                     (32 + g.Sum(e => e.Size)) % 64 != 0);
        foreach (var memref in memrefs)
            plan.Entries.ShouldContain(entry => memref.Address + 0x02000000 >= entry.Address &&
                                                memref.Address + 0x02000000 + 4 <= entry.Address + entry.Size);
    }

    [Fact]
    public void GivenOneRangeLongerThanAGroup_WhenBuildingALongPlan_ThenItIsSplitAcrossGroupsWithoutAGap()
    {
        // Arrange: 300 adjacent 4-byte reads merge into one range of 1200 bytes
        var memrefs = Enumerable.Range(0, 300).Select(i => Plain(i, 0x1000u + (uint)(i * 4), RcConst.Size32)).ToList();

        // Act
        var plan = WatchPlanner.Build(memrefs, new WatchPlannerOptions { Lists = LongLists });

        // Assert
        var reads = plan.Entries.Where(e => e.Address != 0).ToList(); // without padding
        reads.Sum(e => e.Size).ShouldBe(1200);
        for (int i = 1; i < reads.Count; i++)
            reads[i].Address.ShouldBe(reads[i - 1].Address + (uint)reads[i - 1].Size);
        plan.GroupCount.ShouldBe(4);
    }

    [Fact]
    public void GivenAPointerChainLongerThanAGroup_WhenBuildingALongPlan_ThenEveryGroupSetsItsOwnBaseFirst()
    {
        // Arrange: 200 reads of 4 bytes behind one pointer, 16 apart (804 bytes with the pointer: three groups)
        var memrefs = new List<MemRef> { Plain(0, 0x1000, RcConst.Size32), Mask(1, 0, 0x1FFFFFF) };
        for (int i = 1; i <= 200; i++)
            memrefs.Add(Indirect(1 + i, 1, (uint)(i * 16), RcConst.Size32));

        // Act
        var plan = WatchPlanner.Build(memrefs, new WatchPlannerOptions { Lists = LongLists });

        // Assert
        plan.GroupCount.ShouldBe(3);
        plan.Groups.ShouldAllBe(g => g[0].ToString() == "*0x02001000:4");
        plan.Entries.Count(e => e.Relative && !e.SetsBase).ShouldBe(200);
    }

    [Fact]
    public void GivenATwoLevelChainCutByAGroupEnd_WhenBuildingALongPlan_ThenTheNextGroupRebuildsBothLevels()
    {
        // Arrange: 133 plain reads fill group 0 (23) and most of group 1 (110), then a two-level chain whose leaves go on
        // in group 2
        var memrefs = Enumerable.Range(0, 133).Select(i => Plain(i, (uint)(i * 32), RcConst.Size32)).ToList();
        memrefs.Add(Plain(133, 0x10000, RcConst.Size32));
        memrefs.Add(Mask(134, 133, 0x1FFFFFF));
        memrefs.Add(Indirect(135, 134, 0x20, RcConst.Size32));
        memrefs.Add(Mask(136, 135, 0x1FFFFFF));
        for (int i = 0; i < 20; i++)
            memrefs.Add(Indirect(137 + i, 136, (uint)(i * 16), RcConst.Size32));

        // Act
        var plan = WatchPlanner.Build(memrefs, new WatchPlannerOptions { Lists = LongLists });

        // Assert
        plan.GroupCount.ShouldBe(3);
        var group2 = plan.Groups[2].Select(e => e.ToString()).ToList();
        group2.Take(2).ShouldBe(["*0x02010000:4", "*+0x20:4"]);
        group2.Skip(2).ShouldAllBe(text => text.StartsWith('+'));
    }

    [Fact]
    public void GivenMoreReadsThanALongListHolds_WhenBuildingThePlan_ThenPlainReadsMergeUntilTheyFit()
    {
        // Arrange: 600 reads that don't merge on their own
        var memrefs = Enumerable.Range(0, 600).Select(i => Plain(i, (uint)(i * 32), RcConst.Size8)).ToList();

        // Act
        var plan = WatchPlanner.Build(memrefs, new WatchPlannerOptions { Lists = LongLists });

        // Assert
        plan.Entries.Count.ShouldBeLessThanOrEqualTo(LongLists.MaxEntries);
        plan.FitsList.ShouldBeTrue();
        foreach (var memref in memrefs)
            plan.Entries.ShouldContain(entry => memref.Address + 0x02000000 >= entry.Address &&
                                                memref.Address + 0x02000000 < entry.Address + entry.Size);
    }

    [Fact]
    public void GivenAGroupedPlan_WhenGroup1sPayloadIsApplied_ThenOnlyGroup1sBytesBecomeKnown()
    {
        // Arrange
        var memrefs = Enumerable.Range(0, 300).Select(i => Plain(i, (uint)(i * 32), RcConst.Size32)).ToList();
        var plan = WatchPlanner.Build(memrefs, new WatchPlannerOptions { Lists = LongLists });
        var group1 = plan.Groups[1];
        var shadow = new ShadowMemory { Tracking = true };
        var payload = Enumerable.Repeat((byte)0x5A, group1.Sum(e => e.Size)).ToArray();

        // Act
        plan.Apply(1, payload, shadow);

        // Assert
        var word = new byte[4];
        shadow.Read(group1[0].Address - 0x02000000, word).ShouldBe(ShadowMemory.ReadResult.Ok);
        word.ShouldBe([0x5A, 0x5A, 0x5A, 0x5A]);
        shadow.Read(plan.Groups[0][0].Address - 0x02000000, word).ShouldBe(ShadowMemory.ReadResult.Unknown);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GivenAConstantAddedToAPointer_WhenBuildingThePlan_ThenItGoesIntoTheOffsetOfTheReadBehindIt(bool constantFirst)
    {
        // Arrange: K:0xX1000+16 then I:{recall}, or an AddSource chain that starts with the constant
        var memrefs = new List<MemRef>
        {
            Plain(0, 0x1000, RcConst.Size32),
            constantFirst
                ? new(1, true, 0, RcConst.Size32, 1, -1, RcConst.OperandConst, RcConst.OpAddAccumulator,
                      RcConst.OperandAddress, 0, 0, ParentConst: 16)
                : new(1, true, 0, RcConst.Size32, 1, 0, RcConst.OperandAddress, RcConst.OpAdd, RcConst.OperandConst, -1, 16),
            Indirect(2, 1, 0x4, RcConst.Size8),
        };

        // Act
        var plan = WatchPlanner.Build(memrefs);

        // Assert
        plan.Entries.Select(e => e.ToString()).ShouldBe(["*0x02001000:4", "+0x14:1"]);
    }

    [Fact]
    public void GivenAPointerPickedFromATableByAnIndexBehindThePointer_WhenBuildingALongPlan_ThenTheStubReadsTheIndexAndAddsItToTheTable()
    {
        // Arrange
        var memrefs = TableBehindPointer(leaves: 1);

        // Act
        var plan = WatchPlanner.Build(memrefs, new WatchPlannerOptions { Lists = LongLists, IndexedPointers = true });

        // Assert: the index behind the pointer, then the table from that same base (reading the index doesn't move it),
        // plus 4 × index, the entry
        plan.Unsupported.ShouldBeEmpty();
        plan.Entries.Select(e => e.ToString()).ShouldBe([
            "*0x02000BA8:4", "+0x8:1", "=+0x8:1", "*+0x4:4", "i*0x4", "*+0x0:4", "+0x10:1"]);
    }

    [Fact]
    public void GivenAPointerFromATablePlusAValueBehindIt_WhenBuildingALongPlan_ThenTheValueIsReadAsAnIndexBehindThatPointer()
    {
        // Arrange: Pokémon SoulSilver's leaderboards: Q = [entry + 0x18] behind the table entry, the byte at
        // Q + [Q + 0x210] + 0x208
        var memrefs = TableBehindPointer(leaves: 0);
        memrefs.Add(Indirect(6, 5, 0x18, RcConst.Size24));
        memrefs.Add(Indirect(7, 6, 0x210, RcConst.Size32));
        memrefs.Add(Sum(8, 6, 7));
        memrefs.Add(Indirect(9, 8, 0x208, RcConst.Size8));

        // Act
        var plan = WatchPlanner.Build(memrefs, new WatchPlannerOptions { Lists = LongLists, IndexedPointers = true });

        // Assert: Q is set up with the table's index, then the value behind Q replaces that index (the base stays Q)
        plan.Unsupported.ShouldBeEmpty();
        plan.Entries.Select(e => e.ToString()).ShouldBe([
            "*0x02000BA8:4", "+0x8:1", "=+0x8:1", "*+0x4:4", "i*0x4", "*+0x0:4", "*+0x18:4", "+0x210:4", "=+0x210:4",
            "i*0x1", "+0x208:1"]);
    }

    [Fact]
    public void GivenAPointerFromATablePlusAValueBehindAPointerAboveTheTable_WhenBuildingALongPlan_ThenTheReadIsUnsupported()
    {
        // Arrange: the table entry plus the byte at S + 0x20: setting the base up again after reading that index takes
        // the table's index, and the stub holds one
        var memrefs = TableBehindPointer(leaves: 0);
        memrefs.Add(Indirect(6, 0, 0x20, RcConst.Size8));
        memrefs.Add(Sum(7, 5, 6));
        memrefs.Add(Indirect(8, 7, 0x10, RcConst.Size8));

        // Act
        var plan = WatchPlanner.Build(memrefs, new WatchPlannerOptions { Lists = LongLists, IndexedPointers = true });

        // Assert
        plan.Unsupported.ShouldHaveSingleItem().ShouldContain("memref 8");
    }

    [Fact]
    public void GivenAnIndexAtAFixedAddress_WhenBuildingALongPlan_ThenItIsReadAfterTheTableBaseIsSet()
    {
        // Arrange: table = [0x1000] (24 bits), index = 16 bits at 0x2000, times 8
        var memrefs = new List<MemRef>
        {
            Plain(0, 0x1000, RcConst.Size24),
            Plain(1, 0x2000, RcConst.Size16),
            Multiply(2, 1, 8),
            Sum(3, 2, 0),
            Indirect(4, 3, 0x2, RcConst.Size8),
        };

        // Act
        var plan = WatchPlanner.Build(memrefs, new WatchPlannerOptions { Lists = LongLists, IndexedPointers = true });

        // Assert
        plan.Entries.Select(e => e.ToString()).ShouldBe(["0x02002000:2", "*0x02001000:4", "=0x02002000:2", "i*0x8", "+0x2:1"]);
    }

    [Fact]
    public void GivenAStubWithoutIndexedPointers_WhenBuildingALongPlan_ThenTheReadsBehindTheTableAreUnsupported()
    {
        // Arrange
        var memrefs = TableBehindPointer(leaves: 1);

        // Act
        var plan = WatchPlanner.Build(memrefs, new WatchPlannerOptions { Lists = LongLists });

        // Assert: the table entry's pointer and the byte behind it
        plan.Unsupported.Count.ShouldBe(2);
        plan.Entries.ShouldNotContain(e => e.AddsIndex || e.KeepsIndex);
    }

    [Fact]
    public void GivenReadsBehindAnIndexedPointerFillingSeveralGroups_WhenBuildingALongPlan_ThenEachGroupSetsTheIndexAgain()
    {
        // Arrange: 150 four-byte reads 16 bytes apart behind the table entry: 600 bytes
        var memrefs = TableBehindPointer(leaves: 150);

        // Act
        var plan = WatchPlanner.Build(memrefs, new WatchPlannerOptions { Lists = LongLists, IndexedPointers = true });

        // Assert
        plan.GroupCount.ShouldBeGreaterThan(2);
        foreach (var group in plan.Groups.Skip(2))
            group.Take(5).Select(e => e.ToString())
                .ShouldBe(["*0x02000BA8:4", "=+0x8:1", "*+0x4:4", "i*0x4", "*+0x0:4"]);
    }

    [Fact]
    public void GivenChainReadsThatMergeIntoMoreThan64Kb_WhenBuildingALongPlan_ThenNoEntryLosesBytesAndThePlanDoesNotFit()
    {
        // Arrange: 1,100 one-byte reads 64 bytes apart behind one pointer: merged, 70,400 bytes from 0x10, more than
        // 128 groups hold (an entry's 16-bit size used to wrap, and the cut plan looked as if it fit)
        var memrefs = new List<MemRef> { Plain(0, 0x1000, RcConst.Size32) };
        for (int i = 0; i < 1100; i++)
            memrefs.Add(Indirect(1 + i, 0, (uint)(0x10 + 64 * i), RcConst.Size8));

        // Act
        var plan = WatchPlanner.Build(memrefs, new WatchPlannerOptions { Lists = LongLists });

        // Assert
        plan.FitsList.ShouldBeFalse();
        plan.Entries.ShouldAllBe(e => e.Size <= 0x8000);
        var reads = plan.Entries.Where(e => e is { Relative: true, SetsBase: false }).ToList();
        foreach (int i in new[] { 0, 512, 1023, 1099 })
            reads.ShouldContain(e => (int)e.Address <= 0x10 + 64 * i && 0x10 + 64 * i < (int)e.Address + e.Size);
    }

    [Fact]
    public void GivenAReadBeforeAPointerAndReadsThatMergeAcrossGaps_WhenBuildingALongPlan_ThenNoEntryStartsBeforeThePointerAndEndsBehindIt()
    {
        // Arrange: a read at -0x20 and 600 one-byte reads 40 bytes apart from 0 on, which only fit with gaps of 64 closed.
        // Behind a null pointer an entry from -0x20 on begins outside RAM, and the stub sends all of it as zeros
        var memrefs = new List<MemRef> { Plain(0, 0x1000, RcConst.Size24), Indirect(1, 0, 0xFFFFFFE0, RcConst.Size32) };
        for (int i = 0; i < 600; i++)
            memrefs.Add(Indirect(2 + i, 0, (uint)(40 * i), RcConst.Size8));

        // Act
        var plan = WatchPlanner.Build(memrefs, new WatchPlannerOptions { Lists = LongLists, MaskedBases = true });

        // Assert
        plan.FitsList.ShouldBeTrue();
        var reads = plan.Entries.Where(e => e is { Relative: true, SetsBase: false }).ToList();
        reads.ShouldContain(e => (int)e.Address == -0x20 && e.Size == 4);
        reads.ShouldNotContain(e => (int)e.Address < 0 && (int)e.Address + e.Size > 0);
        reads.ShouldContain(e => e.Address == 0);
    }

    [Fact]
    public void GivenMoreChainReadsThanALongListHolds_WhenBuildingThePlan_ThenReadsBehindTheSamePointerMergeUntilTheyFit()
    {
        // Arrange: 600 one-byte reads 4 bytes apart behind one pointer
        var memrefs = new List<MemRef> { Plain(0, 0x1000, RcConst.Size32) };
        for (int i = 0; i < 600; i++)
            memrefs.Add(Indirect(1 + i, 0, (uint)(i * 4), RcConst.Size8));

        // Act
        var plan = WatchPlanner.Build(memrefs, new WatchPlannerOptions { Lists = LongLists });

        // Assert
        plan.FitsList.ShouldBeTrue();
        plan.WastedBytes.ShouldBeGreaterThanOrEqualTo(599 * 3);
        var reads = plan.Entries.Where(e => e is { Relative: true, SetsBase: false }).ToList();
        for (int i = 0; i < 600; i++)
            reads.ShouldContain(e => (int)e.Address <= i * 4 && i * 4 < (int)e.Address + e.Size);
    }

    [Fact]
    public void GivenAnIndexedPayload_WhenItIsApplied_ThenTheValuesLandBehindThePickedTableEntry()
    {
        // Arrange: S = 0x02002000, index 2, table at 0x02003000, entry 2 = 0x02004000, the byte behind it 0x77
        var entries = new[] { "*0x02001000:4", "=+0x8:1", "*0x02001000:4", "*+0x4:4", "i*0x4", "*+0x0:4", "+0x10:1" }
            .Select(WatchEntry.Parse).ToList();
        var payload = new byte[4 + 1 + 4 + 4 + 4 + 1];
        BinaryPrimitives.WriteUInt32LittleEndian(payload, 0x02002000);
        payload[4] = 2;
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(5), 0x02002000);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(9), 0x02003000);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(13), 0x02004000);
        payload[17] = 0x77;
        var shadow = new ShadowMemory { Tracking = true };

        // Act
        WatchPlan.Apply(entries, payload, shadow);

        // Assert
        var word = new byte[4];
        shadow.Read(0x3008, word).ShouldBe(ShadowMemory.ReadResult.Ok);
        BinaryPrimitives.ReadUInt32LittleEndian(word).ShouldBe(0x02004000u);
        var value = new byte[1];
        shadow.Read(0x4010, value).ShouldBe(ShadowMemory.ReadResult.Ok);
        value[0].ShouldBe((byte)0x77);
    }

    [Fact]
    public void GivenPointersReadAs25And24And32Bits_WhenBuildingThePlanForAStubWithMaskedBases_ThenEachBaseCarriesItsMask()
    {
        // Arrange: "& 0x1FFFFFF" on a 32-bit read, a 24-bit read, a plain 32-bit read; a second level read as 24 bits
        var memrefs = new List<MemRef>
        {
            Plain(0, 0x1000, RcConst.Size32), Mask(1, 0, 0x1FFFFFF), Indirect(2, 1, 0x10, RcConst.Size8),
            Plain(3, 0x2000, RcConst.Size24), Indirect(4, 3, 0x20, RcConst.Size24), Indirect(5, 4, 0x8, RcConst.Size8),
            Plain(6, 0x3000, RcConst.Size32), Indirect(7, 6, 0xFE000010, RcConst.Size8),
        };

        // Act
        var plan = WatchPlanner.Build(memrefs, new WatchPlannerOptions { MaskedBases = true });

        // Assert
        plan.Entries.Select(e => e.ToString()).ShouldBe(
        [
            "*0x02001000:4&25", "+0x10:1",
            "*0x02002000:4&24", "*+0x20:4&24", "+0x8:1",
            "*0x02003000:4&32", "+-0x1FFFFF0:1",
        ]);
        plan.MaskedBases.ShouldBeTrue();
    }

    [Theory]
    [InlineData(RcConst.Size16, "*0x02000BA8:4&16")]
    [InlineData(RcConst.Size8, "*0x02000BA8:4&8")]
    public void GivenAPointerReadWithFewerThan24Bits_WhenBuildingThePlanForAStubWithMaskedBases_ThenItsBaseKeepsThoseBits(
        int pointerSize, string baseEntry)
    {
        // Arrange: Pokémon HeartGold's [0xBA8] read as 16 bits, then 16 bits at + 0x1D129C
        var memrefs = new List<MemRef> { Plain(0, 0xBA8, pointerSize), Indirect(1, 0, 0x1D129C, RcConst.Size16) };

        // Act
        var plan = WatchPlanner.Build(memrefs, new WatchPlannerOptions { MaskedBases = true });

        // Assert
        plan.Unsupported.ShouldBeEmpty();
        plan.Entries.Select(e => e.ToString()).ShouldBe([baseEntry, "+0x1D129C:2"]);
    }

    [Fact]
    public void GivenAnIntermediatePointerReadWith16Bits_WhenBuildingThePlanForAStubWithMaskedBases_ThenItsBaseKeeps16Bits()
    {
        // Arrange
        var memrefs = new List<MemRef>
        {
            Plain(0, 0x1000, RcConst.Size24), Indirect(1, 0, 0x20, RcConst.Size16), Indirect(2, 1, 0x8, RcConst.Size8),
        };

        // Act
        var plan = WatchPlanner.Build(memrefs, new WatchPlannerOptions { MaskedBases = true });

        // Assert
        plan.Entries.Select(e => e.ToString()).ShouldBe(["*0x02001000:4&24", "*+0x20:4&16", "+0x8:1"]);
    }

    [Fact]
    public void GivenAPointerReadWith16Bits_WhenBuildingThePlanForAStubWithoutMaskedBases_ThenItIsUnsupported()
    {
        // Arrange
        var memrefs = new List<MemRef> { Plain(0, 0xBA8, RcConst.Size16), Indirect(1, 0, 0x1D129C, RcConst.Size16) };

        // Act
        var plan = WatchPlanner.Build(memrefs);

        // Assert
        plan.Unsupported.ShouldHaveSingleItem().ShouldContain("masked bases");
        plan.Entries.ShouldNotContain(e => e.Relative);
    }

    [Fact]
    public void GivenATablePointerPlusA16BitIndexNamedFirst_WhenBuildingALongPlanWithMaskedBases_ThenThe16BitValueIsTheIndex()
    {
        // Arrange: [0x1000] (32 bits) + the 16 bits at 0x2000, the index the sum's first operand
        var memrefs = new List<MemRef>
        {
            Plain(0, 0x1000, RcConst.Size32),
            Plain(1, 0x2000, RcConst.Size16),
            Sum(2, 1, 0),
            Indirect(3, 2, 0x2, RcConst.Size8),
        };

        // Act
        var plan = WatchPlanner.Build(memrefs,
            new WatchPlannerOptions { Lists = LongLists, IndexedPointers = true, MaskedBases = true });

        // Assert
        plan.Entries.Select(e => e.ToString()).ShouldBe(
            ["0x02002000:2", "*0x02001000:4&32", "=0x02002000:2", "i*0x1", "+0x2:1"]);
    }

    [Fact]
    public void GivenAPointerWithA16BitMask_WhenThePayloadIsApplied_ThenTheBytesLandBehindItsLowHalf()
    {
        // Arrange: the pointer 0x02261860 keeps 0x1860; the stub read the 16 bits at DS 0x021D2AFC
        var entries = new[] { "*0x02000BA8:4&16", "+0x1D129C:2" }.Select(WatchEntry.Parse).ToList();
        byte[] payload = [0x60, 0x18, 0x26, 0x02, 0xD2, 0x04];
        var shadow = new ShadowMemory { Tracking = true };

        // Act
        WatchPlan.Apply(entries, payload, shadow);

        // Assert
        var value = new byte[2];
        shadow.Read(0x1D2AFC, value).ShouldBe(ShadowMemory.ReadResult.Ok);
        BinaryPrimitives.ReadUInt16LittleEndian(value).ShouldBe((ushort)1234);
    }

    [Fact]
    public void GivenOnePointerReadWithTwoMasks_WhenBuildingThePlanForAStubWithMaskedBases_ThenEachMaskSetsItsOwnBase()
    {
        // Arrange: the same pointer as 24 bits and as "& 0x1FFFFFF": they differ for a value with bit 24 set
        var memrefs = new List<MemRef>
        {
            Plain(0, 0x1000, RcConst.Size24), Indirect(1, 0, 0x10, RcConst.Size8),
            Plain(2, 0x1000, RcConst.Size32), Mask(3, 2, 0x1FFFFFF), Indirect(4, 3, 0x10, RcConst.Size8),
        };

        // Act
        var plan = WatchPlanner.Build(memrefs, new WatchPlannerOptions { MaskedBases = true });

        // Assert
        plan.Entries.Select(e => e.ToString()).ShouldBe(["*0x02001000:4&24", "+0x10:1", "*0x02001000:4&25", "+0x10:1"]);
    }

    [Fact]
    public void GivenOnePointerReadWithTwoMasks_WhenBuildingThePlanForAStubWithoutMaskedBases_ThenTheyShareOneBase()
    {
        // Arrange
        var memrefs = new List<MemRef>
        {
            Plain(0, 0x1000, RcConst.Size24), Indirect(1, 0, 0x10, RcConst.Size8),
            Plain(2, 0x1000, RcConst.Size32), Mask(3, 2, 0x1FFFFFF), Indirect(4, 3, 0x10, RcConst.Size8),
        };

        // Act
        var plan = WatchPlanner.Build(memrefs);

        // Assert
        plan.Entries.Select(e => e.ToString()).ShouldBe(["*0x02001000:4", "+0x10:1"]);
    }

    [Fact]
    public void GivenANullPointerWithAMask_WhenThePayloadIsApplied_ThenTheBytesBehindItLandAtTheOffset()
    {
        // Arrange: the pointer is 0, the stub read the two bytes at DS 0x02000010 (the game's code)
        var entries = new[] { "*0x02001000:4&25", "+0x10:2" }.Select(WatchEntry.Parse).ToList();
        byte[] payload = [0, 0, 0, 0, 0xFF, 0xDE];
        var shadow = new ShadowMemory { Tracking = true };

        // Act
        WatchPlan.Apply(entries, payload, shadow);

        // Assert
        var value = new byte[2];
        shadow.Read(0x10, value).ShouldBe(ShadowMemory.ReadResult.Ok);
        BinaryPrimitives.ReadUInt16LittleEndian(value).ShouldBe((ushort)0xDEFF);
    }

    [Fact]
    public void GivenAPointerAbove4MiBWithA22BitMask_WhenThePayloadIsApplied_ThenTheBytesLandWhereRcheevosReads()
    {
        // Arrange: 0x027E1000 & 0x3FFFFF is RA 0x3E1000; the stub read DS 0x023E1010
        var entries = new[] { "*0x02001000:4&22", "+0x10:1" }.Select(WatchEntry.Parse).ToList();
        byte[] payload = [0x00, 0x10, 0x7E, 0x02, 0x5A];
        var shadow = new ShadowMemory { Tracking = true };

        // Act
        WatchPlan.Apply(entries, payload, shadow);

        // Assert
        var value = new byte[1];
        shadow.Read(0x3E1010, value).ShouldBe(ShadowMemory.ReadResult.Ok);
        value[0].ShouldBe((byte)0x5A);
    }

    [Theory]
    [InlineData("=+0x8:1")]
    [InlineData("=0x02002000:2")]
    [InlineData("i*0x4")]
    [InlineData("*0x02001000:4&25")]
    [InlineData("*+0x20:4&32")]
    public void GivenTheTextOfAnIndexEntry_WhenItIsParsedAndPrinted_ThenTheTextIsTheSame(string text)
    {
        // Arrange: (the text)

        // Act
        var printed = WatchEntry.Parse(text).ToString();

        // Assert
        printed.ShouldBe(text);
    }

    private static readonly ListLimits LongLists = new(MaxEntries: 496, MaxGroups: 128, GroupPayload: 480, WindowLines: 10,
                                                       TxWait: 10);

    /// <summary>
    /// Pokémon SoulSilver's shape: S = [0xBA8] (24 bits), the index is the byte at S + 8, the table base [S + 4]; the
    /// entry [table + 4 × index] has <paramref name="leaves"/> four-byte reads behind it from 0x10 on, 16 bytes apart
    /// (one byte for a single leaf).
    /// </summary>
    private static List<MemRef> TableBehindPointer(int leaves)
    {
        var memrefs = new List<MemRef>
        {
            Plain(0, 0xBA8, RcConst.Size24),
            Indirect(1, 0, 0x8, RcConst.Size8),
            Multiply(2, 1, 4),
            Indirect(3, 0, 0x4, RcConst.Size24),
            Sum(4, 2, 3),
            Indirect(5, 4, 0x0, RcConst.Size24),
        };
        for (int i = 0; i < leaves; i++)
            memrefs.Add(Indirect(6 + i, 5, (uint)(0x10 + 16 * i), leaves == 1 ? RcConst.Size8 : RcConst.Size32));
        return memrefs;
    }

    /// <summary>Memref <paramref name="parentIndex"/>'s value times <paramref name="factor"/>.</summary>
    private static MemRef Multiply(int index, int parentIndex, uint factor) =>
        new(index, true, 0, RcConst.Size32, 1, parentIndex, RcConst.OperandAddress, RcConst.OpMult, RcConst.OperandConst,
            -1, factor);

    /// <summary>The sum of two memrefs' values, as an AddSource chain (or a Remember of one) builds it.</summary>
    private static MemRef Sum(int index, int parentIndex, int modifierIndex) =>
        new(index, true, 0, RcConst.Size32, 1, parentIndex, RcConst.OperandAddress, RcConst.OpAddAccumulator,
            RcConst.OperandAddress, modifierIndex, 0);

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
