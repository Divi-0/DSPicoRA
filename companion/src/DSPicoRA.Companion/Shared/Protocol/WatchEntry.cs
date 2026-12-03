using System.Buffers.Binary;
using System.Globalization;

namespace DSPicoRA.Companion.Shared.Protocol;

/// <summary>
/// One entry of the stub's watch list: an address and a size word (bits 0-15 size, bit 30 SET_BASE, bit 31
/// RELATIVE). Text form: <c>0x02123456:4</c>, <c>*0x02100450:4</c>, <c>*+0xAC:4</c>,
/// <c>+0x20:2</c>.
/// </summary>
public readonly record struct WatchEntry(uint Address, uint SizeWord)
{
    public int Size => (int)(SizeWord & RaProtocol.WatchSizeMask);
    public bool SetsBase => (SizeWord & RaProtocol.WatchFlagSetBase) != 0;
    public bool Relative => (SizeWord & RaProtocol.WatchFlagRelative) != 0;

    public static WatchEntry Absolute(uint address, int size) => new(address, (uint)size);
    public static WatchEntry Base(uint address) => new(address, 4 | RaProtocol.WatchFlagSetBase);
    public static WatchEntry RelativeBase(int offset) =>
        new((uint)offset, 4 | RaProtocol.WatchFlagSetBase | RaProtocol.WatchFlagRelative);
    public static WatchEntry RelativeRead(int offset, int size) =>
        new((uint)offset, (uint)size | RaProtocol.WatchFlagRelative);

    public override string ToString()
    {
        string prefix = (SetsBase ? "*" : "") + (Relative ? "+" : "");
        if (Relative && (int)Address < 0)
            return $"{prefix}-0x{-(long)(int)Address:X}:{Size}";
        return Relative ? $"{prefix}0x{Address:X}:{Size}" : $"{prefix}0x{Address:X8}:{Size}";
    }

    public static WatchEntry Parse(string spec)
    {
        uint flags = 0;
        var s = spec.Trim();
        if (s.StartsWith('*')) { flags |= RaProtocol.WatchFlagSetBase; s = s[1..]; }
        if (s.StartsWith('+')) { flags |= RaProtocol.WatchFlagRelative; s = s[1..]; }
        var parts = s.Split(':');
        uint size = parts.Length > 1 ? (uint)ParseInt(parts[1]) : 4;
        if (size == 0 || size > RaProtocol.WatchSizeMask)
            throw new FormatException($"bad size in '{spec}'");
        if ((flags & RaProtocol.WatchFlagSetBase) != 0 && size != 4)
            throw new FormatException("a base pointer (*) must have size 4");
        return new WatchEntry((uint)ParseInt(parts[0]), size | flags);
    }

    private static long ParseInt(string s)
    {
        s = s.Trim();
        bool neg = s.StartsWith('-');
        if (neg) s = s[1..];
        long v = s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? long.Parse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture)
            : long.Parse(s, CultureInfo.InvariantCulture);
        return neg ? -v : v;
    }
}

public static class WatchBlock
{
    /// <summary>
    /// A watch block: header + entries only (8 + 8·n bytes). The stub adopts it when the transfer ends with a
    /// short packet, so a length that is a multiple of 64 is padded by 8 bytes. Under 64 bytes (≤ 6 entries) it is
    /// one USB packet and lands within a frame; a longer block takes a few frames.
    /// </summary>
    public static byte[] Build(ushort version, IReadOnlyList<WatchEntry> entries)
    {
        if (entries.Count > RaProtocol.WatchMaxEntries)
            throw new ArgumentException($"at most {RaProtocol.WatchMaxEntries} entries");
        int length = RaProtocol.WatchEntriesOffset + RaProtocol.WatchEntrySize * entries.Count;
        if (length % 64 == 0 && length < RaProtocol.BlockSize)
            length += 8;
        var block = new byte[length];
        BinaryPrimitives.WriteUInt32LittleEndian(block, RaProtocol.WatchMagic);
        BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(4), version);
        BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(6), (ushort)entries.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(8 + 8 * i), entries[i].Address);
            BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(12 + 8 * i), entries[i].SizeWord);
        }
        return block;
    }
}
