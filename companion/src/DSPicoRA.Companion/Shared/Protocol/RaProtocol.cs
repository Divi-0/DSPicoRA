namespace DSPicoRA.Companion.Shared.Protocol;

/// <summary>
/// Constants of the DS ↔ PC protocol. Mirrors protocol/ra_protocol.h (a test checks that they match).
/// Spec: protocol/PROTOCOL.md, "Stock-firmware path (protocol 2)".
/// </summary>
public static class RaProtocol
{
    public const int BlockSize = 512;

    public const uint FrameMagic = 0x31464152;   // "RAF1": 512-byte packets (RA firmware channel)
    public const uint Frame2Magic = 0x32464152;  // "RAF2": header + payload (stock firmware, rausb stub)
    public const int FrameHeaderSize = 32;
    public const int FramePayloadMax = BlockSize - FrameHeaderSize;

    public const uint WatchMagic = 0x31574152;   // "RAW1"
    public const int WatchEntriesOffset = 8;
    public const int WatchEntrySize = 8;
    public const int WatchMaxEntries = (BlockSize - WatchEntriesOffset) / WatchEntrySize; // 63

    /// <summary>"RAW2": a list in several blocks, with groups (stubs with <see cref="InfoFeatureLongLists"/>).</summary>
    public const uint Watch2Magic = 0x32574152;
    public const int Watch2EntriesOffset = 16;
    /// <summary>Entries in every RAW2 block but the last (which then is exactly <see cref="BlockSize"/> bytes).</summary>
    public const int Watch2BlockEntries = (BlockSize - Watch2EntriesOffset) / WatchEntrySize; // 62
    /// <summary>Size word flag: this entry starts the next group.</summary>
    public const uint WatchFlagGroup = 0x20000000;
    /// <summary>Size word flag: after copying, this 1-, 2- or 4-byte entry's value becomes the index (stubs with
    /// <see cref="InfoFeatureIndex"/>).</summary>
    public const uint WatchFlagKeepIndex = 0x08000000;
    /// <summary>Size word flag: a size-0 entry that adds index × its address to the base.</summary>
    public const uint WatchFlagAddIndex = 0x04000000;
    /// <summary>Size word field of a SET_BASE entry (stubs with <see cref="InfoFeatureMaskedBase"/>): the width n of the
    /// pointer's mask. The base becomes 0x02000000 + (value &amp; (2^n - 1)), the DS address of the RA address the set
    /// computes; 0 = the base is the value.</summary>
    public const uint WatchBaseBitsMask = 0x003F0000;
    public const int WatchBaseBitsShift = 16;

    /// <summary>"RAF3": a frame packet that carries one group of a RAW2 list.</summary>
    public const uint Frame3Magic = 0x33464152;

    public const uint WatchAddrMin = 0x02000000;
    public const uint WatchAddrEnd = 0x03000000;

    public const int StockProtocolVersion = 2;
    public const uint WatchSizeMask = 0x0000FFFF;
    public const uint WatchFlagSetBase = 0x40000000;
    public const uint WatchFlagRelative = 0x80000000;

    public const uint InfoVaddr = 0x0F000100;
    public const uint InfoMagic = 0x31494152;    // "RAI1"
    public const int InfoSize = 32;
    public const uint InfoFeatureHash = 1 << 0;
    public const uint InfoFeatureChains = 1 << 1;
    public const uint InfoFeatureShortBlock = 1 << 2;
    public const uint InfoFeatureStats = 1 << 3;
    public const uint InfoFeatureTxWait = 1 << 4;
    /// <summary>Not a game: the Connect App (dspicora.nds) waiting for a <see cref="HelloMagic"/> block.</summary>
    public const uint InfoFeatureConnectApp = 1 << 5;
    /// <summary>The launcher asked for cheats; the loader left them out so achievements can run.</summary>
    public const uint InfoFeatureCheatsOff = 1 << 6;
    /// <summary>RAW2 lists and RAF3 frames; the second info block says what a list may hold.</summary>
    public const uint InfoFeatureLongLists = 1 << 7;
    /// <summary>Indexed pointers: <see cref="WatchFlagKeepIndex"/> and <see cref="WatchFlagAddIndex"/>.</summary>
    public const uint InfoFeatureIndex = 1 << 8;
    /// <summary>Delta packets: a RAW2 list with <see cref="Watch2FlagDelta"/> gets them.</summary>
    public const uint InfoFeatureDelta = 1 << 9;
    /// <summary>Masked bases: SET_BASE entries may carry the pointer's mask (<see cref="WatchBaseBitsMask"/>).</summary>
    public const uint InfoFeatureMaskedBase = 1 << 10;
    /// <summary>Backlog: a RAW2 list with <see cref="Watch2FlagBacklog"/> also gets group 0 of the VBlanks the stub couldn't
    /// send, later, in <see cref="Frame4Magic"/> packets.</summary>
    public const uint InfoFeatureBacklog = 1 << 11;
    /// <summary>u16 in the second info block: bytes the stub keeps for last-sent group copies.</summary>
    public const int Info2DeltaBytesOffset = 0x0A;
    /// <summary>u16 in the second info block: bytes of the stub's backlog queue.</summary>
    public const int Info2BacklogBytesOffset = 0x0C;

    /// <summary>u32 flags in a RAW2 block's header.</summary>
    public const int Watch2FlagsOffset = 0x0C;
    /// <summary>RAW2 flag: this PC decodes delta packets.</summary>
    public const uint Watch2FlagDelta = 1 << 0;
    /// <summary>RAW2 flag: this PC takes backlog packets (<see cref="Frame4Magic"/>).</summary>
    public const uint Watch2FlagBacklog = 1 << 1;
    /// <summary>"RAF4": records of group 0 from VBlanks the stub couldn't send, oldest first (<see cref="BacklogRecord"/>).
    /// Header as RAF3 up to 0x17.</summary>
    public const uint Frame4Magic = 0x34464152;
    /// <summary>RAF4: u16, VBlanks the stub couldn't record because its queue was full (low 16 bits).</summary>
    public const int Frame4DroppedOffset = 0x18;
    /// <summary>RAF4: u8, records in the packet.</summary>
    public const int Frame4RecordsOffset = 0x1A;
    /// <summary>A backlog record: u32 VBlank, u16 data bytes, u8 flags, u8 0, then the data.</summary>
    public const int BacklogRecordHeaderSize = 8;
    /// <summary>Backlog record flag: the data is group 0's whole payload (else a delta against the record before).</summary>
    public const int BacklogRecordFull = 1 << 0;
    /// <summary>The stub keeps a backlog only for a group 0 of at most this many payload bytes.</summary>
    public const int BacklogGroup0Max = FramePayloadMax - BacklogRecordHeaderSize;
    /// <summary>In a RAF3 group byte: the payload is a delta (mask, then the changed words).</summary>
    public const int Frame3GroupDelta = 0x80;
    public const int Frame3GroupMask = 0x7F;
    /// <summary>The mask at the start of a delta payload: bit i = word i of the group's payload changed.</summary>
    public const int DeltaMaskSize = 16;
    /// <summary>Groups with at most this many payload bytes never get delta packets.</summary>
    public const int DeltaMinPayload = 96;

    /// <summary>"RAT1": u32 magic, u32 key, u32 value; changes a stub setting.</summary>
    public const uint TuneMagic = 0x31544152;
    public const int TuneSize = 12;
    /// <summary>Tune key: every group's next packet is full (the PC lost track of a group).</summary>
    public const uint TuneKeyKeyframe = 11;
    /// <summary>u32 DS-side build version (major &lt;&lt; 16 | minor &lt;&lt; 8 | patch), 0 for older stubs.</summary>
    public const int InfoStubVersionOffset = 0x1C;
    /// <summary>Second info block, right behind the first; older stubs send zeros for it.</summary>
    public const uint Info2Vaddr = InfoVaddr + InfoSize;
    public const int Info2Size = 16;

    public const uint HelloMagic = 0x31434152;   // "RAC1": companion -> Connect App
    public const int HelloSize = 32;
    public const int HelloUserOffset = 8;
    public const int HelloUserLength = 24;
    public const ushort HelloFlagLoggedIn = 1 << 0;

    public const int UsbVid = 0x1209;
    public const int UsbPid = 0x0001;

    /// <summary>Measured on hardware: frame packets of at most this many payload bytes go out
    /// every frame (60/s). Longer payloads still arrive, but not every frame.</summary>
    public const int FastPayloadMax = 96;

    /// <summary>Same for stubs with <see cref="InfoFeatureTxWait"/>: the window stays open until a long packet is out.
    /// Measured on hardware with Beyblade's set (273 B, 2026-12-02): 60 packets/s.</summary>
    public const int FastPayloadMaxTxWait = 273;

    /// <summary>Watch blocks shorter than one USB packet (64 bytes) are adopted within a frame.</summary>
    public const int FastWatchEntriesMax = 6;
}
