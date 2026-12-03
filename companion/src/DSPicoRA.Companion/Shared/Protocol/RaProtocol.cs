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
    /// <summary>u32 DS-side build version (major &lt;&lt; 16 | minor &lt;&lt; 8 | patch), 0 for older stubs.</summary>
    public const int InfoStubVersionOffset = 0x1C;
    /// <summary>The DS-side build this companion was made with (RA_STUB_VERSION); the simulated DS reports it.</summary>
    public const uint StubVersion = (0 << 16) | (1 << 8) | 0;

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
