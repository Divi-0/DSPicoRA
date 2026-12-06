using System.Buffers.Binary;
using System.Text;

namespace DSPicoRA.Companion.Shared.Protocol;

/// <summary>One frame packet from the stub (RAF1, RAF2, RAF3, or a RAF4 backlog packet).</summary>
public sealed class FramePacket
{
    public uint Magic { get; init; }
    /// <summary>VBlank counter of the stub (counts every VBlank, also skipped ones).</summary>
    public uint VBlank { get; init; }
    /// <summary>Packet sequence number; a gap means lost packets.</summary>
    public uint Seq { get; init; }
    public ushort ListVersion { get; init; }
    /// <summary>Skip counters; RAF3 carries only their low 16 bits.</summary>
    public uint SkipOwner { get; init; }
    public uint SkipLock { get; init; }
    public uint SkipHost { get; init; }
    public uint GameCodeRaw { get; init; }
    public required byte[] Payload { get; init; }
    /// <summary>RAF3: the group of the list whose payload this is (RAF1/RAF2: always 0, the whole list).</summary>
    public int Group { get; init; }
    /// <summary>RAF3: the payload is a delta against the group's last packet (<see cref="DeltaDecoder"/>).</summary>
    public bool IsDelta { get; init; }
    /// <summary>RAF3: groups in the list (0 = no list); RAF1/RAF2: 1.</summary>
    public int Groups { get; init; } = 1;
    /// <summary>RAF3: version of a RAW2 list still arriving (0 = none), and how many of its blocks are in.</summary>
    public ushort LoadingVersion { get; init; }
    public int LoadedBlocks { get; init; }
    public int LoadBlocks { get; init; }
    /// <summary>RAF4: VBlanks the stub couldn't record because its queue was full (low 16 bits).</summary>
    public int BacklogDropped { get; init; }
    /// <summary>RAF4: records in the payload (<see cref="BacklogRecord.Parse"/>).</summary>
    public int BacklogRecords { get; init; }

    /// <summary>RAF3 or RAF4: the header carries the group, the group count and 16-bit skip counters.</summary>
    public bool IsGrouped => Magic is RaProtocol.Frame3Magic or RaProtocol.Frame4Magic;
    /// <summary>RAF4: the payload is records of group 0 from VBlanks the stub couldn't send then.</summary>
    public bool IsBacklog => Magic == RaProtocol.Frame4Magic;

    public string GameCode => GameCodeToString(GameCodeRaw);

    public static string GameCodeToString(uint raw)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(b, raw);
        var sb = new StringBuilder(4);
        foreach (var c in b)
            sb.Append(c is >= 0x20 and < 0x7F ? (char)c : '?');
        return sb.ToString();
    }

    public static FramePacket? Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < RaProtocol.FrameHeaderSize)
            return null;
        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(data);
        if (!IsMagic(magic))
            return null;
        int plen = BinaryPrimitives.ReadUInt16LittleEndian(data[0x0E..]);
        if (plen > RaProtocol.FramePayloadMax || data.Length < RaProtocol.FrameHeaderSize + plen)
            return null;
        bool grouped = magic is RaProtocol.Frame3Magic or RaProtocol.Frame4Magic;
        bool backlog = magic == RaProtocol.Frame4Magic;
        bool loading = magic == RaProtocol.Frame3Magic;
        return new FramePacket
        {
            Magic = magic,
            VBlank = BinaryPrimitives.ReadUInt32LittleEndian(data[0x04..]),
            Seq = BinaryPrimitives.ReadUInt32LittleEndian(data[0x08..]),
            ListVersion = BinaryPrimitives.ReadUInt16LittleEndian(data[0x0C..]),
            GameCodeRaw = BinaryPrimitives.ReadUInt32LittleEndian(data[0x1C..]),
            Payload = data.Slice(RaProtocol.FrameHeaderSize, plen).ToArray(),
            SkipOwner = grouped ? BinaryPrimitives.ReadUInt16LittleEndian(data[0x12..]) : BinaryPrimitives.ReadUInt32LittleEndian(data[0x10..]),
            SkipLock = grouped ? BinaryPrimitives.ReadUInt16LittleEndian(data[0x14..]) : BinaryPrimitives.ReadUInt32LittleEndian(data[0x14..]),
            SkipHost = grouped ? BinaryPrimitives.ReadUInt16LittleEndian(data[0x16..]) : BinaryPrimitives.ReadUInt32LittleEndian(data[0x18..]),
            Group = grouped ? data[0x10] & RaProtocol.Frame3GroupMask : 0,
            IsDelta = grouped && (data[0x10] & RaProtocol.Frame3GroupDelta) != 0,
            Groups = grouped ? data[0x11] : 1,
            LoadingVersion = loading ? BinaryPrimitives.ReadUInt16LittleEndian(data[0x18..]) : (ushort)0,
            LoadedBlocks = loading ? data[0x1A] : 0,
            LoadBlocks = loading ? data[0x1B] : 0,
            BacklogDropped = backlog ? BinaryPrimitives.ReadUInt16LittleEndian(data[RaProtocol.Frame4DroppedOffset..]) : 0,
            BacklogRecords = backlog ? data[RaProtocol.Frame4RecordsOffset] : 0,
        };
    }

    public static bool IsMagic(uint magic) =>
        magic is RaProtocol.FrameMagic or RaProtocol.Frame2Magic or RaProtocol.Frame3Magic or RaProtocol.Frame4Magic;
}

/// <summary>
/// Cuts the CDC byte stream into frame packets and resyncs on the magic. RAF1 packets are 512 bytes, RAF2, RAF3 and RAF4
/// packets are the header plus the payload length.
/// </summary>
public sealed class FrameReader
{
    private byte[] _buf = new byte[4096];
    private int _len;

    public long Resyncs { get; private set; }

    public List<FramePacket> Feed(ReadOnlySpan<byte> data)
    {
        EnsureCapacity(_len + data.Length);
        data.CopyTo(_buf.AsSpan(_len));
        _len += data.Length;

        var frames = new List<FramePacket>();
        int pos = 0;
        while (_len - pos >= RaProtocol.FrameHeaderSize)
        {
            var span = _buf.AsSpan(pos, _len - pos);
            uint magic = BinaryPrimitives.ReadUInt32LittleEndian(span);
            if (!FramePacket.IsMagic(magic))
            {
                Resyncs++;
                int idx = FindMagic(span[1..]);
                if (idx < 0)
                {
                    pos = Math.Max(pos, _len - 3); // keep a possible partial magic
                    break;
                }
                pos += 1 + idx;
                continue;
            }

            int length;
            if (magic == RaProtocol.FrameMagic)
                length = RaProtocol.BlockSize;
            else
            {
                int plen = BinaryPrimitives.ReadUInt16LittleEndian(span[0x0E..]);
                if (plen > RaProtocol.FramePayloadMax)
                {
                    Resyncs++;
                    pos += 1; // not a real header
                    continue;
                }
                length = RaProtocol.FrameHeaderSize + plen;
            }
            if (span.Length < length)
                break;
            var f = FramePacket.Parse(span[..length]);
            if (f != null)
                frames.Add(f);
            pos += length;
        }

        if (pos > 0)
        {
            Buffer.BlockCopy(_buf, pos, _buf, 0, _len - pos);
            _len -= pos;
        }
        return frames;
    }

    private static int FindMagic(ReadOnlySpan<byte> span)
    {
        // "RAF1" .. "RAF4": 'R' 'A' 'F' '1'|'2'|'3'|'4'
        int start = 0;
        while (true)
        {
            int i = span[start..].IndexOf("RAF"u8);
            if (i < 0)
                return -1;
            i += start;
            if (i + 3 >= span.Length)
                return i; // partial at the end: keep it
            if (span[i + 3] is (byte)'1' or (byte)'2' or (byte)'3' or (byte)'4')
                return i;
            start = i + 1;
        }
    }

    private void EnsureCapacity(int needed)
    {
        if (needed <= _buf.Length)
            return;
        Array.Resize(ref _buf, Math.Max(needed, _buf.Length * 2));
    }
}
