using System.Buffers.Binary;

namespace DSPicoRA.Companion.Shared.Protocol;

/// <summary>
/// The stub's info block at <see cref="RaProtocol.InfoVaddr"/>: protocol, features, game code, game hash and the
/// DS-side build version (0 from stubs older than the field).
/// </summary>
public sealed record InfoBlock(int Protocol, uint Features, string GameCode, string? Hash, uint StubVersion = 0)
{
    public bool HasHash => (Features & RaProtocol.InfoFeatureHash) != 0;
    public bool SupportsChains => (Features & RaProtocol.InfoFeatureChains) != 0;
    public bool SupportsShortBlocks => (Features & RaProtocol.InfoFeatureShortBlock) != 0;
    public bool WaitsForLongFrames => (Features & RaProtocol.InfoFeatureTxWait) != 0;
    /// <summary>The Connect App (dspicora.nds), not a game: answer with a hello block.</summary>
    public bool IsConnectApp => (Features & RaProtocol.InfoFeatureConnectApp) != 0;
    /// <summary>Cheats were requested for this game and left out by the loader.</summary>
    public bool CheatsLeftOut => (Features & RaProtocol.InfoFeatureCheatsOff) != 0;
    /// <summary>Payload bytes that still reach the PC every frame with this stub.</summary>
    public int FastPayloadMax => WaitsForLongFrames ? RaProtocol.FastPayloadMaxTxWait : RaProtocol.FastPayloadMax;

    /// <summary>"0.1.0", or null for a stub that doesn't report its version.</summary>
    public string? StubVersionText => StubVersionToText(StubVersion);

    public static string? StubVersionToText(uint version) =>
        version == 0 ? null : $"{version >> 16}.{(version >> 8) & 0xFF}.{version & 0xFF}";

    /// <summary>Null if the payload isn't an info block (an older stub sends zeros for the virtual address).</summary>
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
        return new InfoBlock(protocol, features, code, hash, stubVersion);
    }
}
