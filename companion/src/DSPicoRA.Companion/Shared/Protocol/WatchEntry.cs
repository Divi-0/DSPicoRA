using System.Buffers.Binary;
using System.Globalization;

namespace DSPicoRA.Companion.Shared.Protocol;

/// <summary>
/// One entry of the stub's watch list: an address and a size word (bits 0-15 size, bits 16-21 a base's mask width,
/// bit 26 ADD_INDEX, bit 27 KEEP_INDEX, bit 30 SET_BASE, bit 31 RELATIVE). Text form: <c>0x02123456:4</c>,
/// <c>*0x02100450:4</c>, <c>*0x02100450:4&amp;25</c> (a pointer masked to 25 bits), <c>*+0xAC:4</c>, <c>+0x20:2</c>,
/// <c>=+0x5:1</c> (keeps the index), <c>i*4</c> (adds index × 4 to the base).
/// </summary>
public readonly record struct WatchEntry(uint Address, uint SizeWord)
{
    public int Size => AddsIndex ? 0 : (int)(SizeWord & RaProtocol.WatchSizeMask);
    public bool SetsBase => (SizeWord & RaProtocol.WatchFlagSetBase) != 0;
    public bool Relative => (SizeWord & RaProtocol.WatchFlagRelative) != 0;
    /// <summary>Its value becomes the index (<see cref="RaProtocol.WatchFlagKeepIndex"/>).</summary>
    public bool KeepsIndex => (SizeWord & RaProtocol.WatchFlagKeepIndex) != 0;
    /// <summary>Reads nothing, adds index × <see cref="Address"/> to the base (<see cref="RaProtocol.WatchFlagAddIndex"/>).</summary>
    public bool AddsIndex => (SizeWord & RaProtocol.WatchFlagAddIndex) != 0;
    /// <summary>Starts the next group of a RAW2 list (not part of the text form).</summary>
    public bool StartsGroup => (SizeWord & RaProtocol.WatchFlagGroup) != 0;

    /// <summary>The width of the pointer's mask a SET_BASE entry carries (<see cref="RaProtocol.WatchBaseBitsMask"/>);
    /// 0: none, the base is the value.</summary>
    public int BaseBits => SetsBase ? (int)((SizeWord & RaProtocol.WatchBaseBitsMask) >> RaProtocol.WatchBaseBitsShift) : 0;

    public WatchEntry WithGroupStart() => this with { SizeWord = SizeWord | RaProtocol.WatchFlagGroup };
    public WatchEntry WithKeepIndex() => this with { SizeWord = SizeWord | RaProtocol.WatchFlagKeepIndex };
    /// <summary>A SET_BASE entry whose pointer the set masks to <paramref name="bits"/> bits (1-32; 0: no mask).</summary>
    public WatchEntry WithBaseBits(int bits) => this with
    {
        SizeWord = (SizeWord & ~RaProtocol.WatchBaseBitsMask) |
                   ((uint)Math.Clamp(bits, 0, 32) << RaProtocol.WatchBaseBitsShift),
    };

    /// <summary>The base this SET_BASE entry sets from the pointer <paramref name="value"/> it read, as the stub sets it:
    /// with a mask, the DS address of the RA address <c>value &amp; mask</c>.</summary>
    public uint BaseFrom(uint value) => BaseBits switch
    {
        0 => value,
        >= 32 => RaProtocol.WatchAddrMin + value,
        var bits => RaProtocol.WatchAddrMin + (value & (uint.MaxValue >> (32 - bits))),
    };

    public static WatchEntry Absolute(uint address, int size) => new(address, (uint)size);
    public static WatchEntry Base(uint address) => new(address, 4 | RaProtocol.WatchFlagSetBase);
    public static WatchEntry RelativeBase(int offset) =>
        new((uint)offset, 4 | RaProtocol.WatchFlagSetBase | RaProtocol.WatchFlagRelative);
    public static WatchEntry RelativeRead(int offset, int size) =>
        new((uint)offset, (uint)size | RaProtocol.WatchFlagRelative);
    public static WatchEntry AddIndex(uint scale) => new(scale, RaProtocol.WatchFlagAddIndex);

    public override string ToString()
    {
        if (AddsIndex)
            return $"i*0x{Address:X}";
        string prefix = (KeepsIndex ? "=" : "") + (SetsBase ? "*" : "") + (Relative ? "+" : "");
        string mask = BaseBits == 0 ? "" : $"&{BaseBits}";
        if (Relative && (int)Address < 0)
            return $"{prefix}-0x{-(long)(int)Address:X}:{Size}{mask}";
        return Relative ? $"{prefix}0x{Address:X}:{Size}{mask}" : $"{prefix}0x{Address:X8}:{Size}{mask}";
    }

    public static WatchEntry Parse(string spec)
    {
        uint flags = 0;
        var s = spec.Trim();
        if (s.StartsWith("i*", StringComparison.Ordinal))
            return AddIndex((uint)ParseInt(s[2..]));
        if (s.StartsWith('=')) { flags |= RaProtocol.WatchFlagKeepIndex; s = s[1..]; }
        if (s.StartsWith('*')) { flags |= RaProtocol.WatchFlagSetBase; s = s[1..]; }
        if (s.StartsWith('+')) { flags |= RaProtocol.WatchFlagRelative; s = s[1..]; }
        int bits = 0;
        if (s.IndexOf('&') is var amp and >= 0)
        {
            bits = (int)ParseInt(s[(amp + 1)..]);
            s = s[..amp];
            if ((flags & RaProtocol.WatchFlagSetBase) == 0 || bits is < 1 or > 32)
                throw new FormatException($"a mask (&1 to &32) belongs to a base pointer (*) in '{spec}'");
        }
        var parts = s.Split(':');
        uint size = parts.Length > 1 ? (uint)ParseInt(parts[1]) : 4;
        if (size == 0 || size > RaProtocol.WatchSizeMask)
            throw new FormatException($"bad size in '{spec}'");
        if ((flags & RaProtocol.WatchFlagSetBase) != 0 && size != 4)
            throw new FormatException("a base pointer (*) must have size 4");
        if ((flags & RaProtocol.WatchFlagKeepIndex) != 0 && size is not (1 or 2 or 4))
            throw new FormatException("an index (=) must have size 1, 2 or 4");
        return new WatchEntry((uint)ParseInt(parts[0]), size | flags).WithBaseBits(bits);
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

    /// <summary>
    /// The blocks of a RAW2 list, to be sent in order. Every block but the last holds
    /// <see cref="RaProtocol.Watch2BlockEntries"/> entries and is exactly 512 bytes, so the USB packets of one block
    /// never run into the next; the last is 16 + 8·n bytes, padded by 8 off a multiple of 64.
    /// </summary>
    /// <param name="flags">RAW2 flags (<see cref="RaProtocol.Watch2FlagDelta"/>), in every block.</param>
    public static IReadOnlyList<byte[]> BuildLong(ushort version, IReadOnlyList<WatchEntry> entries, uint flags = 0)
    {
        int blockCount = Math.Max(1, (entries.Count + RaProtocol.Watch2BlockEntries - 1) / RaProtocol.Watch2BlockEntries);
        if (blockCount > 255 || entries.Count > ushort.MaxValue)
            throw new ArgumentException($"{entries.Count} entries don't fit a RAW2 list");
        var blocks = new List<byte[]>(blockCount);
        for (int b = 0; b < blockCount; b++)
        {
            int first = b * RaProtocol.Watch2BlockEntries;
            int count = Math.Min(RaProtocol.Watch2BlockEntries, entries.Count - first);
            int length = RaProtocol.Watch2EntriesOffset + RaProtocol.WatchEntrySize * count;
            if (length % 64 == 0 && length < RaProtocol.BlockSize)
                length += 8;
            var block = new byte[length];
            BinaryPrimitives.WriteUInt32LittleEndian(block, RaProtocol.Watch2Magic);
            BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(4), version);
            BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(6), (ushort)count);
            block[8] = (byte)b;
            block[9] = (byte)blockCount;
            BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(10), (ushort)entries.Count);
            BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(RaProtocol.Watch2FlagsOffset), flags);
            for (int i = 0; i < count; i++)
            {
                var e = entries[first + i];
                BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(RaProtocol.Watch2EntriesOffset + 8 * i), e.Address);
                BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(RaProtocol.Watch2EntriesOffset + 4 + 8 * i), e.SizeWord);
            }
            blocks.Add(block);
        }
        return blocks;
    }
}
