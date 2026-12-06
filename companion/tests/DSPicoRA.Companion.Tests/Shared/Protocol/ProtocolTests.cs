using System.Buffers.Binary;
using System.Text.RegularExpressions;
using DSPicoRA.Companion.Features.WatchPlanning;
using DSPicoRA.Companion.Shared.Protocol;
using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.Tests.Shared.Protocol;

public class ProtocolTests
{
    [Fact]
    public void GivenRaProtocolH_WhenReadingItsDefines_ThenTheCompanionsConstantsMatch()
    {
        // Arrange
        string header = FindHeader();

        // Act
        var defines = ReadDefines(header);

        // Assert
        defines["RA_FRAME_MAGIC"].ShouldBe(RaProtocol.FrameMagic);
        defines["RA_FRAME2_MAGIC"].ShouldBe(RaProtocol.Frame2Magic);
        defines["RA_WATCH_MAGIC"].ShouldBe(RaProtocol.WatchMagic);
        defines["RA_BLOCK_SIZE"].ShouldBe((uint)RaProtocol.BlockSize);
        defines["RA_FRAME_HEADER_SIZE"].ShouldBe((uint)RaProtocol.FrameHeaderSize);
        defines["RA_STOCK_PROTOCOL_VERSION"].ShouldBe((uint)RaProtocol.StockProtocolVersion);
        defines["RA_WATCH_SIZE_MASK"].ShouldBe(RaProtocol.WatchSizeMask);
        defines["RA_WATCH_FLAG_SET_BASE"].ShouldBe(RaProtocol.WatchFlagSetBase);
        defines["RA_WATCH_FLAG_RELATIVE"].ShouldBe(RaProtocol.WatchFlagRelative);
        defines["RA_INFO_VADDR"].ShouldBe(RaProtocol.InfoVaddr);
        defines["RA_INFO_MAGIC"].ShouldBe(RaProtocol.InfoMagic);
        defines["RA_INFO_SIZE"].ShouldBe((uint)RaProtocol.InfoSize);
        defines["RA_INFO_OFS_STUB_VERSION"].ShouldBe((uint)RaProtocol.InfoStubVersionOffset);
        // the DS-side version comes from the release tag, never from the header: its fallback is 0 (no version)
        ((defines["RA_STUB_VERSION_MAJOR"] << 16) | (defines["RA_STUB_VERSION_MINOR"] << 8) | defines["RA_STUB_VERSION_PATCH"])
            .ShouldBe(0u);
        defines["RA_WATCH_ADDR_MIN"].ShouldBe(RaProtocol.WatchAddrMin);
        defines["RA_WATCH_ADDR_END"].ShouldBe(RaProtocol.WatchAddrEnd);
        defines["RA_INFO_FEATURE_TX_WAIT"].ShouldBe(RaProtocol.InfoFeatureTxWait);
        defines["RA_INFO_FEATURE_CONNECT_APP"].ShouldBe(RaProtocol.InfoFeatureConnectApp);
        defines["RA_INFO_FEATURE_CHEATS_OFF"].ShouldBe(RaProtocol.InfoFeatureCheatsOff);
        defines["RA_INFO_FEATURE_LONG_LISTS"].ShouldBe(RaProtocol.InfoFeatureLongLists);
        (defines["RA_INFO_VADDR"] + defines["RA_INFO_SIZE"]).ShouldBe(RaProtocol.Info2Vaddr); // RA_INFO2_VADDR
        defines["RA_INFO2_SIZE"].ShouldBe((uint)RaProtocol.Info2Size);
        defines["RA_WATCH2_MAGIC"].ShouldBe(RaProtocol.Watch2Magic);
        defines["RA_WATCH2_OFS_ENTRIES"].ShouldBe((uint)RaProtocol.Watch2EntriesOffset);
        defines["RA_WATCH_FLAG_GROUP"].ShouldBe(RaProtocol.WatchFlagGroup);
        defines["RA_WATCH_FLAG_KEEP_INDEX"].ShouldBe(RaProtocol.WatchFlagKeepIndex);
        defines["RA_WATCH_FLAG_ADD_INDEX"].ShouldBe(RaProtocol.WatchFlagAddIndex);
        defines["RA_INFO_FEATURE_INDEX"].ShouldBe(RaProtocol.InfoFeatureIndex);
        defines["RA_INFO_FEATURE_DELTA"].ShouldBe(RaProtocol.InfoFeatureDelta);
        defines["RA_INFO_FEATURE_MASKED_BASE"].ShouldBe(RaProtocol.InfoFeatureMaskedBase);
        defines["RA_WATCH_BASE_BITS_MASK"].ShouldBe(RaProtocol.WatchBaseBitsMask);
        defines["RA_WATCH_BASE_BITS_SHIFT"].ShouldBe((uint)RaProtocol.WatchBaseBitsShift);
        defines["RA_INFO2_OFS_DELTA_BYTES"].ShouldBe((uint)RaProtocol.Info2DeltaBytesOffset);
        defines["RA_WATCH2_OFS_FLAGS"].ShouldBe((uint)RaProtocol.Watch2FlagsOffset);
        defines["RA_WATCH2_FLAG_DELTA"].ShouldBe(RaProtocol.Watch2FlagDelta);
        defines["RA_FRAME3_GROUP_DELTA"].ShouldBe((uint)RaProtocol.Frame3GroupDelta);
        defines["RA_FRAME3_GROUP_MASK"].ShouldBe((uint)RaProtocol.Frame3GroupMask);
        defines["RA_DELTA_MASK_SIZE"].ShouldBe((uint)RaProtocol.DeltaMaskSize);
        defines["RA_DELTA_MIN_PAYLOAD"].ShouldBe((uint)RaProtocol.DeltaMinPayload);
        defines["RA_TUNE_MAGIC"].ShouldBe(RaProtocol.TuneMagic);
        defines["RA_TUNE_SIZE"].ShouldBe((uint)RaProtocol.TuneSize);
        defines["RA_TUNE_KEY_KEYFRAME"].ShouldBe(RaProtocol.TuneKeyKeyframe);
        defines["RA_FRAME3_MAGIC"].ShouldBe(RaProtocol.Frame3Magic);
        defines["RA_INFO_FEATURE_BACKLOG"].ShouldBe(RaProtocol.InfoFeatureBacklog);
        defines["RA_INFO2_OFS_BACKLOG_BYTES"].ShouldBe((uint)RaProtocol.Info2BacklogBytesOffset);
        defines["RA_WATCH2_FLAG_BACKLOG"].ShouldBe(RaProtocol.Watch2FlagBacklog);
        defines["RA_FRAME4_MAGIC"].ShouldBe(RaProtocol.Frame4Magic);
        defines["RA_FRAME4_OFS_DROPPED"].ShouldBe((uint)RaProtocol.Frame4DroppedOffset);
        defines["RA_FRAME4_OFS_RECORDS"].ShouldBe((uint)RaProtocol.Frame4RecordsOffset);
        defines["RA_BACKLOG_REC_HEADER_SIZE"].ShouldBe((uint)RaProtocol.BacklogRecordHeaderSize);
        defines["RA_BACKLOG_REC_FULL"].ShouldBe((uint)RaProtocol.BacklogRecordFull);
        defines["RA_HELLO_MAGIC"].ShouldBe(RaProtocol.HelloMagic);
        defines["RA_HELLO_SIZE"].ShouldBe((uint)RaProtocol.HelloSize);
        defines["RA_HELLO_OFS_USER"].ShouldBe((uint)RaProtocol.HelloUserOffset);
        defines["RA_HELLO_FLAG_LOGGED_IN"].ShouldBe((uint)RaProtocol.HelloFlagLoggedIn);
        defines["RA_USB_VID"].ShouldBe((uint)RaProtocol.UsbVid);
        defines["RA_USB_PID"].ShouldBe((uint)RaProtocol.UsbPid);
    }

    [Fact]
    public void GivenFramesBetweenGarbage_WhenFedInOddSizedChunks_ThenEveryFrameComesOutAndTheReaderResyncs()
    {
        // Arrange
        var stream = new List<byte>();
        stream.AddRange("garbageRAF"u8.ToArray()); // a fake partial magic
        stream.AddRange(CreateFrame2(1, 7, [1, 2, 3, 4]));
        stream.AddRange(CreateFrame2(2, 7, []));
        stream.AddRange([0xFF, 0x00]);
        stream.AddRange(CreateFrame2(3, 8, Enumerable.Range(0, 88).Select(value => (byte)value).ToArray()));
        var bytes = stream.ToArray();
        var reader = new FrameReader();

        // Act
        var frames = new List<FramePacket>();
        for (int offset = 0; offset < bytes.Length; offset += 13) // odd chunk size: headers split across reads
            frames.AddRange(reader.Feed(bytes.AsSpan(offset, Math.Min(13, bytes.Length - offset))));

        // Assert
        frames.Select(f => f.Seq).ShouldBe([1u, 2u, 3u]);
        frames[0].Payload.ShouldBe([1, 2, 3, 4]);
        frames[1].Payload.ShouldBeEmpty();
        frames[2].Payload.Length.ShouldBe(88);
        frames[2].ListVersion.ShouldBe((ushort)8);
        frames[0].GameCode.ShouldBe("A2LP");
        reader.Resyncs.ShouldBeGreaterThan(0);
    }

    [Theory]
    [InlineData(1, 16)]
    [InlineData(6, 56)]
    [InlineData(7, 72)]   // 64 would end on a full packet: padded
    [InlineData(15, 136)] // 128: padded
    [InlineData(20, 168)]
    public void GivenWatchEntries_WhenBuildingTheWatchBlock_ThenItsLengthAvoidsMultiplesOf64(int count, int expected)
    {
        // Arrange
        var entries = Enumerable.Range(0, count).Select(index => WatchEntry.Absolute(0x02000000u + (uint)index * 4, 4)).ToList();

        // Act
        var block = WatchBlock.Build(42, entries);

        // Assert
        block.Length.ShouldBe(expected);
        BinaryPrimitives.ReadUInt32LittleEndian(block).ShouldBe(RaProtocol.WatchMagic);
        BinaryPrimitives.ReadUInt16LittleEndian(block.AsSpan(6)).ShouldBe((ushort)count);
    }

    [Theory]
    [InlineData("0x02123456:4")]
    [InlineData("*0x02100450:4")]
    [InlineData("*+0xAC:4")]
    [InlineData("+0x20:2")]
    [InlineData("+-0x4:1")]
    public void GivenAWatchEntrySpec_WhenParsingAndPrintingIt_ThenTheSameTextComesBack(string spec)
    {
        // Arrange: the spec (parameter)

        // Act
        string text = WatchEntry.Parse(spec).ToString();

        // Assert
        text.ShouldBe(spec);
    }

    [Fact]
    public void GivenAnInfoBlock_WhenDecodingIt_ThenHashGameCodeAndChainSupportComeOut()
    {
        // Arrange
        var block = new byte[32];
        BinaryPrimitives.WriteUInt32LittleEndian(block, RaProtocol.InfoMagic);
        BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(4), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(6), 0xF);
        "A2LP"u8.CopyTo(block.AsSpan(8));
        Convert.FromHexString("1b828754cdf0d8a78ed23fa68f7e46dc").CopyTo(block, 12);

        // Act
        var info = InfoBlock.Decode(block);

        // Assert
        info.ShouldNotBeNull();
        info.Hash.ShouldBe("1b828754cdf0d8a78ed23fa68f7e46dc");
        info.GameCode.ShouldBe("A2LP");
        info.SupportsChains.ShouldBeTrue();
    }

    [Fact]
    public void GivenABlockWithoutTheInfoMagic_WhenDecodingIt_ThenThereIsNoInfo()
    {
        // Arrange
        var block = new byte[32];

        // Act
        var info = InfoBlock.Decode(block);

        // Assert
        info.ShouldBeNull();
    }

    [Fact]
    public void GivenAChainWithANonRamBase_WhenApplyingTheStubsPayload_ThenShadowMemoryFollowsTheStubsChainRules()
    {
        // Arrange: the payload as the stub builds it for *0x02001000:4, +0x10:2, *0x0F000100:4 (not RAM), +0x10:2
        var entries = new[]
        {
            WatchEntry.Base(0x02001000), WatchEntry.RelativeRead(0x10, 2),
            WatchEntry.Base(0x0F000100), WatchEntry.RelativeRead(0x10, 2),
        };
        var payload = new byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(payload, 0x02100000);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(4), 0x1234);
        // the stub sends the virtual address' bytes (here: info magic), but base must not follow a non-RAM read
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(6), RaProtocol.InfoMagic);
        var shadow = new ShadowMemory { Tracking = true };

        // Act
        WatchPlan.Apply(entries, payload, shadow);

        // Assert
        var word = new byte[4];
        shadow.Read(0x1000, word).ShouldBe(ShadowMemory.ReadResult.Ok);
        BinaryPrimitives.ReadUInt32LittleEndian(word).ShouldBe(0x02100000u);
        var halfword = new byte[2];
        shadow.Read(0x100010, halfword).ShouldBe(ShadowMemory.ReadResult.Ok);
        BinaryPrimitives.ReadUInt16LittleEndian(halfword).ShouldBe((ushort)0x1234);
        shadow.Read(0x10, halfword).ShouldBe(ShadowMemory.ReadResult.Unknown);
        shadow.Read(0x1000000, halfword).ShouldBe(ShadowMemory.ReadResult.Unreadable); // DTCM
    }

    [Fact]
    public void GivenAnInfoBlockFollowedByTheSecondOne_WhenDecodingIt_ThenTheListLimitsComeOut()
    {
        // Arrange
        var payload = new byte[RaProtocol.InfoSize + RaProtocol.Info2Size];
        BinaryPrimitives.WriteUInt32LittleEndian(payload, RaProtocol.InfoMagic);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(6), (ushort)(RaProtocol.InfoFeatureLongLists | 0x7));
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(32), 496);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(34), 128);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(36), 480);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(38), 10);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(40), 12);

        // Act
        var info = InfoBlock.Decode(payload);

        // Assert
        info.ShouldNotBeNull().Lists.ShouldBe(new ListLimits(496, 128, 480, 10, 12));
    }

    [Fact]
    public void GivenAnOlderStubsZerosForTheSecondInfoBlock_WhenDecodingIt_ThenThereAreNoListLimits()
    {
        // Arrange
        var payload = new byte[RaProtocol.InfoSize + RaProtocol.Info2Size];
        BinaryPrimitives.WriteUInt32LittleEndian(payload, RaProtocol.InfoMagic);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(6), 0x1F);

        // Act
        var info = InfoBlock.Decode(payload);

        // Assert
        info.ShouldNotBeNull().Lists.ShouldBeNull();
    }

    [Fact]
    public void GivenARaf3PacketBetweenRaf2Packets_WhenFed_ThenItsGroupAndLoadingStateComeOut()
    {
        // Arrange
        var raf3 = CreateFrame2(2, 0, [9, 8, 7]);
        BinaryPrimitives.WriteUInt32LittleEndian(raf3, RaProtocol.Frame3Magic);
        raf3[0x10] = 2;                                                 // group
        raf3[0x11] = 5;                                                 // groups
        BinaryPrimitives.WriteUInt16LittleEndian(raf3.AsSpan(0x12), 3); // skipped: ARM9
        BinaryPrimitives.WriteUInt16LittleEndian(raf3.AsSpan(0x18), 77); // list arriving
        raf3[0x1A] = 1;
        raf3[0x1B] = 4;
        var stream = CreateFrame2(1, 7, [1]).Concat(raf3).Concat(CreateFrame2(3, 7, [2])).ToArray();
        var reader = new FrameReader();

        // Act
        var frames = reader.Feed(stream);

        // Assert
        frames.Select(f => f.Seq).ShouldBe([1u, 2u, 3u]);
        var grouped = frames[1];
        grouped.IsGrouped.ShouldBeTrue();
        (grouped.Group, grouped.Groups).ShouldBe((2, 5));
        grouped.SkipOwner.ShouldBe(3u);
        (grouped.LoadingVersion, grouped.LoadedBlocks, grouped.LoadBlocks).ShouldBe(((ushort)77, 1, 4));
        grouped.Payload.ShouldBe([9, 8, 7]);
        (frames[0].Group, frames[0].Groups).ShouldBe((0, 1));
    }

    [Fact]
    public void GivenARaf4PacketAfterGarbage_WhenFed_ThenItsDropCountAndRecordCountComeOut()
    {
        // Arrange
        var raf4 = CreateFrame2(2, 9, new byte[12]);
        BinaryPrimitives.WriteUInt32LittleEndian(raf4, RaProtocol.Frame4Magic);
        raf4[0x11] = 3;                                                  // groups
        BinaryPrimitives.WriteUInt16LittleEndian(raf4.AsSpan(0x12), 31); // skipped: ARM9
        BinaryPrimitives.WriteUInt16LittleEndian(raf4.AsSpan(RaProtocol.Frame4DroppedOffset), 4);
        raf4[RaProtocol.Frame4RecordsOffset] = 1;
        var stream = "xyRA"u8.ToArray().Concat(raf4).Concat(CreateFrame2(3, 9, [5])).ToArray();
        var reader = new FrameReader();

        // Act
        var frames = reader.Feed(stream);

        // Assert
        frames.Select(f => f.Seq).ShouldBe([2u, 3u]);
        var backlog = frames[0];
        backlog.IsBacklog.ShouldBeTrue();
        backlog.IsGrouped.ShouldBeTrue();
        (backlog.Group, backlog.Groups, backlog.IsDelta).ShouldBe((0, 3, false));
        backlog.SkipOwner.ShouldBe(31u);
        (backlog.BacklogDropped, backlog.BacklogRecords).ShouldBe((4, 1));
        backlog.LoadingVersion.ShouldBe((ushort)0);
        frames[1].IsBacklog.ShouldBeFalse();
    }

    [Theory]
    [InlineData(1, new[] { 24 })]
    [InlineData(6, new[] { 72 })]        // 64 would end on a full packet: padded
    [InlineData(62, new[] { 512 })]
    [InlineData(63, new[] { 512, 24 })]
    [InlineData(130, new[] { 512, 512, 64 + 8 })]
    public void GivenALongList_WhenBuildingItsBlocks_ThenEveryBlockButTheLastIsExactly512Bytes(int count, int[] lengths)
    {
        // Arrange
        var entries = Enumerable.Range(0, count).Select(index => WatchEntry.Absolute(0x02000000u + (uint)index * 4, 4)).ToList();

        // Act
        var blocks = WatchBlock.BuildLong(42, entries);

        // Assert
        blocks.Select(b => b.Length).ShouldBe(lengths);
        for (int b = 0; b < blocks.Count; b++)
        {
            BinaryPrimitives.ReadUInt32LittleEndian(blocks[b]).ShouldBe(RaProtocol.Watch2Magic);
            blocks[b][8].ShouldBe((byte)b);
            blocks[b][9].ShouldBe((byte)blocks.Count);
            BinaryPrimitives.ReadUInt16LittleEndian(blocks[b].AsSpan(10)).ShouldBe((ushort)count);
        }
    }

    [Fact]
    public void GivenALongListWithGroupFlags_WhenBuildingItsBlocks_ThenEntriesKeepTheirFlagsInOrder()
    {
        // Arrange
        var entries = new[]
        {
            WatchEntry.Absolute(0x02000000, 4), WatchEntry.Absolute(0x02000010, 2).WithGroupStart(),
            WatchEntry.RelativeRead(-8, 1),
        };

        // Act
        var block = WatchBlock.BuildLong(7, entries).ShouldHaveSingleItem();

        // Assert
        BinaryPrimitives.ReadUInt16LittleEndian(block.AsSpan(6)).ShouldBe((ushort)3);
        BinaryPrimitives.ReadUInt32LittleEndian(block.AsSpan(16 + 8 + 4)).ShouldBe(2u | RaProtocol.WatchFlagGroup);
        BinaryPrimitives.ReadUInt32LittleEndian(block.AsSpan(16 + 16)).ShouldBe(unchecked((uint)-8));
    }

    /// <summary>Walks up from the test binaries to the repo's protocol/ra_protocol.h.</summary>
    private static string FindHeader()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "protocol", "ra_protocol.h");
            if (File.Exists(path))
                return path;
        }
        throw new FileNotFoundException("protocol/ra_protocol.h not found above " + AppContext.BaseDirectory);
    }

    /// <summary>The header's numeric defines, plain (<c>0x…</c>, decimal, optionally parenthesised) and <c>(1 &lt;&lt; n)</c>.</summary>
    private static Dictionary<string, uint> ReadDefines(string header)
    {
        string text = File.ReadAllText(header);
        var defines = Regex.Matches(text, @"#define\s+(RA_\w+)\s+\(?(0x[0-9A-Fa-f]+|\d+)\b")
            .ToDictionary(match => match.Groups[1].Value, match => Convert.ToUInt32(match.Groups[2].Value,
                match.Groups[2].Value.StartsWith("0x") ? 16 : 10));
        foreach (Match match in Regex.Matches(text, @"#define\s+(RA_\w+)\s+\(1 << (\d+)\)"))
            defines[match.Groups[1].Value] = 1u << int.Parse(match.Groups[2].Value);
        return defines;
    }

    /// <summary>An <c>RAF2</c> frame packet for game A2LP; the stub's VBlank counter runs at twice the sequence.</summary>
    private static byte[] CreateFrame2(uint sequence, ushort listVersion, byte[] payload)
    {
        var frame = new byte[32 + payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(frame, RaProtocol.Frame2Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(4), sequence * 2); // VBlank counter
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(8), sequence);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(12), listVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(14), (ushort)payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(28), 0x504C3241); // "A2LP"
        payload.CopyTo(frame, 32);
        return frame;
    }
}
