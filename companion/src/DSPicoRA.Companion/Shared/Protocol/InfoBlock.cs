using System.Buffers.Binary;

namespace DSPicoRA.Companion.Shared.Protocol;

/// <summary>
/// The stub's info block at <see cref="RaProtocol.InfoVaddr"/>: protocol, features, game code, game hash and the
/// DS-side build version (0 from stubs older than the field). <see cref="Lists"/> comes from the second info block
/// (<see cref="RaProtocol.Info2Vaddr"/>), null when the stub has no RAW2 lists.
/// </summary>
public sealed record InfoBlock(int Protocol, uint Features, string GameCode, string? Hash, uint StubVersion = 0,
                               ListLimits? Lists = null)
{
    public bool HasHash => (Features & RaProtocol.InfoFeatureHash) != 0;
    public bool SupportsChains => (Features & RaProtocol.InfoFeatureChains) != 0;
    /// <summary>Indexed pointers (<see cref="RaProtocol.WatchFlagKeepIndex"/>, <see cref="RaProtocol.WatchFlagAddIndex"/>).</summary>
    public bool SupportsIndex => (Features & RaProtocol.InfoFeatureIndex) != 0;
    public bool SupportsShortBlocks => (Features & RaProtocol.InfoFeatureShortBlock) != 0;
    /// <summary>Delta packets for a RAW2 list that asks for them (<see cref="RaProtocol.Watch2FlagDelta"/>).</summary>
    public bool SupportsDelta => (Features & RaProtocol.InfoFeatureDelta) != 0 && Lists != null;
    /// <summary>Group 0 of VBlanks the stub couldn't send, later, for a RAW2 list that asks for it
    /// (<see cref="RaProtocol.Watch2FlagBacklog"/>).</summary>
    public bool SupportsBacklog => (Features & RaProtocol.InfoFeatureBacklog) != 0 && Lists != null;
    /// <summary>The stub resolves a pointer the way rcheevos does when its SET_BASE entry carries the mask
    /// (<see cref="RaProtocol.WatchBaseBitsMask"/>): a null pointer then reads the start of RAM, as on an emulator.</summary>
    public bool SupportsMaskedBase => (Features & RaProtocol.InfoFeatureMaskedBase) != 0;
    public bool WaitsForLongFrames => (Features & RaProtocol.InfoFeatureTxWait) != 0;
    /// <summary>The Connect App (dspicora.nds), not a game: answer with a hello block.</summary>
    public bool IsConnectApp => (Features & RaProtocol.InfoFeatureConnectApp) != 0;
    /// <summary>Cheats were requested for this game and left out by the loader.</summary>
    public bool CheatsLeftOut => (Features & RaProtocol.InfoFeatureCheatsOff) != 0;
    /// <summary>Payload bytes that still reach the PC every frame with this stub. A stub with long lists waits long
    /// enough for a whole group (measured 2026-12-05: 504-byte packets went out in ~8.2 lines, every window at a limit
    /// of 10).</summary>
    public int FastPayloadMax => Lists is { TxWait: >= 9 } lists ? lists.GroupPayload - 4
        : WaitsForLongFrames ? RaProtocol.FastPayloadMaxTxWait : RaProtocol.FastPayloadMax;

    /// <summary>"0.1.0", or null for a stub that doesn't report its version.</summary>
    public string? StubVersionText => StubVersionToText(StubVersion);

    public static string? StubVersionToText(uint version) =>
        version == 0 ? null : $"{version >> 16}.{(version >> 8) & 0xFF}.{version & 0xFF}";

    /// <summary>
    /// Null if the payload isn't an info block (an older stub sends zeros for the virtual address). The payload is the
    /// first info block, optionally followed by the second (<see cref="RaProtocol.Info2Size"/> bytes).
    /// </summary>
    public static InfoBlock? Decode(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < RaProtocol.InfoSize)
            return null;
        if (BinaryPrimitives.ReadUInt32LittleEndian(payload) != RaProtocol.InfoMagic)
            return null;
        int protocol = BinaryPrimitives.ReadUInt16LittleEndian(payload[4..]);
        uint features = BinaryPrimitives.ReadUInt16LittleEndian(payload[6..]);
        string code = FramePacket.GameCodeToString(BinaryPrimitives.ReadUInt32LittleEndian(payload[8..]));
        string? hash = (features & RaProtocol.InfoFeatureHash) != 0
            ? Convert.ToHexStringLower(payload.Slice(12, 16))
            : null;
        uint stubVersion = BinaryPrimitives.ReadUInt32LittleEndian(payload[RaProtocol.InfoStubVersionOffset..]);
        ListLimits? lists = null;
        if ((features & RaProtocol.InfoFeatureLongLists) != 0 &&
            payload.Length >= RaProtocol.InfoSize + RaProtocol.Info2Size)
            lists = ListLimits.Decode(payload.Slice(RaProtocol.InfoSize, RaProtocol.Info2Size));
        return new InfoBlock(protocol, features, code, hash, stubVersion, lists);
    }
}

/// <summary>What a RAW2 list may hold on this stub, and how its windows send groups (second info block).</summary>
public sealed record ListLimits(int MaxEntries, int MaxGroups, int GroupPayload, int WindowLines, int TxWait)
{
    /// <summary>Null when a field is out of range (no list could be planned with it).</summary>
    public static ListLimits? Decode(ReadOnlySpan<byte> info2)
    {
        int maxEntries = BinaryPrimitives.ReadUInt16LittleEndian(info2);
        int maxGroups = BinaryPrimitives.ReadUInt16LittleEndian(info2[2..]);
        int groupPayload = BinaryPrimitives.ReadUInt16LittleEndian(info2[4..]);
        if (maxEntries == 0 || maxGroups is 0 or > 255 || groupPayload is 0 or > RaProtocol.FramePayloadMax)
            return null;
        return new ListLimits(maxEntries, maxGroups, groupPayload,
            BinaryPrimitives.ReadUInt16LittleEndian(info2[6..]), BinaryPrimitives.ReadUInt16LittleEndian(info2[8..]));
    }
}
