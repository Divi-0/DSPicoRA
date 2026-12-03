using System.Buffers.Binary;
using System.Text;

namespace DSPicoRA.Companion.Shared.Protocol;

/// <summary>One frame packet from the stub (RAF1 or RAF2).</summary>
public sealed class FramePacket
{
    public uint Magic { get; init; }
    /// <summary>VBlank counter of the stub (counts every VBlank, also skipped ones).</summary>
    public uint VBlank { get; init; }
    /// <summary>Packet sequence number; a gap means lost packets.</summary>
    public uint Seq { get; init; }
    public ushort ListVersion { get; init; }
    public uint SkipOwner { get; init; }
    public uint SkipLock { get; init; }
    public uint SkipHost { get; init; }
    public uint GameCodeRaw { get; init; }
    public required byte[] Payload { get; init; }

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
        if (magic != RaProtocol.FrameMagic && magic != RaProtocol.Frame2Magic)
            return null;
        int plen = BinaryPrimitives.ReadUInt16LittleEndian(data[0x0E..]);
        if (plen > RaProtocol.FramePayloadMax || data.Length < RaProtocol.FrameHeaderSize + plen)
            return null;
        return new FramePacket
        {
            Magic = magic,
            VBlank = BinaryPrimitives.ReadUInt32LittleEndian(data[0x04..]),
            Seq = BinaryPrimitives.ReadUInt32LittleEndian(data[0x08..]),
            ListVersion = BinaryPrimitives.ReadUInt16LittleEndian(data[0x0C..]),
            SkipOwner = BinaryPrimitives.ReadUInt32LittleEndian(data[0x10..]),
            SkipLock = BinaryPrimitives.ReadUInt32LittleEndian(data[0x14..]),
            SkipHost = BinaryPrimitives.ReadUInt32LittleEndian(data[0x18..]),
            GameCodeRaw = BinaryPrimitives.ReadUInt32LittleEndian(data[0x1C..]),
            Payload = data.Slice(RaProtocol.FrameHeaderSize, plen).ToArray(),
        };
    }
}

/// <summary>
/// Cuts the CDC byte stream into frame packets and resyncs on the magic. RAF1 packets are 512 bytes, RAF2 packets
/// are the header plus the payload length.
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
            if (magic != RaProtocol.FrameMagic && magic != RaProtocol.Frame2Magic)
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
        // "RAF1" / "RAF2": 'R' 'A' 'F' '1'|'2'
        int start = 0;
        while (true)
        {
            int i = span[start..].IndexOf("RAF"u8);
            if (i < 0)
                return -1;
            i += start;
            if (i + 3 >= span.Length)
                return i; // partial at the end: keep it
            if (span[i + 3] is (byte)'1' or (byte)'2')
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
