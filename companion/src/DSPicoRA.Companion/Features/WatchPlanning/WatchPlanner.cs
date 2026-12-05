using System.Buffers.Binary;
using DSPicoRA.Companion.Shared.Protocol;
using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.Features.WatchPlanning;

/// <summary>
/// The watch list for one game, built from the memory references rcheevos holds for its achievements, leaderboards
/// and rich presence, and the way to put each frame's payload back into the <see cref="ShadowMemory"/>.
/// </summary>
public sealed class WatchPlan
{
    public required IReadOnlyList<WatchEntry> Entries { get; init; }
    public int PayloadBytes => Entries.Sum(e => e.Size);
    /// <summary>Distinct reads rcheevos makes: plain addresses, pointer-chain leaves.</summary>
    public int AbsoluteReads { get; init; }
    public int ChainLeaves { get; init; }
    public int ChainRoots { get; init; }
    /// <summary>Bytes sent that rcheevos doesn't need (gaps closed by merging, padding).</summary>
    public int WastedBytes { get; init; }
    public IReadOnlyList<string> Unsupported { get; init; } = [];
    public IReadOnlyList<string> Notes { get; init; } = [];
    /// <summary>Payload bytes that go out every frame with the stub this plan was made for.</summary>
    public int FastPayloadMax { get; init; } = RaProtocol.FastPayloadMax;

    public bool FitsStub => FitsWatchBlock && PayloadBytes <= RaProtocol.FramePayloadMax;
    /// <summary>The entries fit one watch block. A longer payload only gets clipped (the stub and <see cref="Apply"/> agree
    /// on that); more entries can't be sent at all.</summary>
    public bool FitsWatchBlock => Entries.Count <= RaProtocol.WatchMaxEntries;
    /// <summary>One packet per frame at 60/s (see <see cref="FastPayloadMax"/>).</summary>
    public bool FitsEveryFrame => PayloadBytes <= FastPayloadMax;

    /// <summary>
    /// Writes a frame payload into the shadow memory, resolving pointer chains exactly like the stub does
    /// (rausb.c sendFramePacket): the base starts invalid each frame, a SET_BASE entry makes its value the base if it
    /// was read from RAM in full, relative entries use base + offset.
    /// </summary>
    public static void Apply(IReadOnlyList<WatchEntry> entries, ReadOnlySpan<byte> payload, ShadowMemory shadow)
    {
        int ofs = 0;
        uint baseValue = 0;
        bool baseValid = false;
        foreach (var e in entries)
        {
            int left = payload.Length - ofs;
            if (left <= 0)
                break;
            int size = Math.Min(e.Size, left);
            bool clipped = size < e.Size;
            var bytes = payload.Slice(ofs, size);
            ofs += size;

            uint address = e.Relative ? baseValue + e.Address : e.Address;
            bool readable = (!e.Relative || baseValid) && InDsRam(address, size);
            if (readable)
                shadow.Write(address - ShadowMemory.DsRamBase, bytes);
            if (e.SetsBase)
            {
                baseValid = readable && size == 4 && !clipped;
                baseValue = baseValid ? BinaryPrimitives.ReadUInt32LittleEndian(bytes) : 0;
            }
        }
    }

    public void Apply(ReadOnlySpan<byte> payload, ShadowMemory shadow) => Apply(Entries, payload, shadow);

    public static bool InDsRam(uint address, int size) =>
        address >= RaProtocol.WatchAddrMin && address < RaProtocol.WatchAddrEnd &&
        (uint)size <= RaProtocol.WatchAddrEnd - address;
}

public sealed class WatchPlannerOptions
{
    public int MaxEntries { get; init; } = RaProtocol.WatchMaxEntries;
    /// <summary>Extra absolute reads (RA addresses) learned from shadow misses.</summary>
    public IReadOnlyCollection<(uint Address, int Bytes)> ExtraReads { get; init; } = [];
    /// <summary><see cref="InfoBlock.FastPayloadMax"/> of the connected stub.</summary>
    public int FastPayloadMax { get; init; } = RaProtocol.FastPayloadMax;
}

public static class WatchPlanner
{
    private sealed class Node
    {
        public required uint Root;                // RA address of the root pointer
        public required int[] Path;               // offsets of the intermediate pointers below the root
        public readonly List<(int Offset, int Bytes)> Leaves = [];
        public readonly SortedDictionary<int, Node> Children = [];
    }

    public static WatchPlan Build(IReadOnlyList<MemRef> memrefs, WatchPlannerOptions? options = null)
    {
        options ??= new WatchPlannerOptions();
        var unsupported = new List<string>();
        var notes = new List<string>();
        var absolute = new List<(uint Ra, int Bytes)>();
        var roots = new SortedDictionary<uint, Node>();
        int chainLeaves = 0;

        foreach (var m in memrefs)
        {
            if (!m.Modified)
            {
                if (m.ValueType == RcConst.ValueTypeNone)
                    continue;
                AddAbsolute(m.Address, RcConst.ReadBytes(m.RcSize));
                continue;
            }
            if (m.ModifierType != RcConst.OpIndirectRead)
                continue; // arithmetic on other memrefs: no memory read of its own

            int bytes = RcConst.ReadBytes(m.RcSize);
            if (m.ModifierOperandType != RcConst.OperandConst || m.ModifierMemRef >= 0)
            {
                unsupported.Add($"memref {m.Index}: AddAddress with a non-constant offset");
                continue;
            }
            var path = ResolvePointer(memrefs, m.Parent, out string? why);
            if (path == null)
            {
                unsupported.Add($"memref {m.Index}: {why}");
                continue;
            }
            var node = GetNode(roots, path.Value.Root, path.Value.Offsets);
            node.Leaves.Add(((int)m.ModifierConst, bytes));
            chainLeaves++;
        }

        foreach (var (address, bytes) in options.ExtraReads)
            AddAbsolute(address, bytes);

        // ---- emit chain entries (tree walk, re-establishing a base after a child changed it)
        var chainEntries = new List<WatchEntry>();
        var baseCovers = new List<(uint Ra, int Bytes)>(); // root pointers: the SET_BASE entry already delivers them
        foreach (var root in roots.Values)
        {
            baseCovers.Add((root.Root, 4));
            Emit(root, chainEntries, [WatchEntry.Base(ShadowMemory.DsRamBase + root.Root)]);
        }

        // ---- absolute reads: drop what a root SET_BASE entry delivers, merge, convert
        absolute.RemoveAll(a => baseCovers.Any(c => a.Ra >= c.Ra && a.Ra + (uint)a.Bytes <= c.Ra + (uint)c.Bytes));
        var ranges = MergeRanges(absolute.Select(a => (a.Ra, a.Bytes)), 0);
        int wasted = 0;
        int budget = options.MaxEntries - chainEntries.Count - 1; // keep one entry for padding
        if (ranges.Count > budget && budget > 0)
            ranges = MergeClosest(ranges, budget, ref wasted);

        var entries = new List<WatchEntry>(ranges.Count + chainEntries.Count + 1);
        foreach (var (ra, len) in ranges)
            entries.Add(WatchEntry.Absolute(ShadowMemory.DsRamBase + ra, len));
        entries.AddRange(chainEntries);

        // keep the packet length (32 + payload) off multiples of 64: Windows would hold a packet without a short end
        int payload = entries.Sum(e => e.Size);
        if ((RaProtocol.FrameHeaderSize + payload) % 64 == 0)
        {
            entries.Add(WatchEntry.Absolute(0, 4)); // outside RAM: the stub sends zeros
            wasted += 4;
        }

        if (entries.Count > RaProtocol.WatchMaxEntries)
            notes.Add($"{entries.Count} entries: more than the stub's {RaProtocol.WatchMaxEntries}, the rest is cut off");
        payload = entries.Sum(e => e.Size);
        if (payload > RaProtocol.FramePayloadMax)
            notes.Add($"{payload} payload bytes: more than the stub's {RaProtocol.FramePayloadMax}, the rest is cut off");
        else if (payload > options.FastPayloadMax)
            notes.Add($"{payload} payload bytes: more than {options.FastPayloadMax}, so not every frame reaches the PC");

        return new WatchPlan
        {
            Entries = entries,
            AbsoluteReads = absolute.Count,
            ChainLeaves = chainLeaves,
            ChainRoots = roots.Count,
            WastedBytes = wasted,
            Unsupported = unsupported,
            Notes = notes,
            FastPayloadMax = options.FastPayloadMax,
        };

        void AddAbsolute(uint ra, int bytes)
        {
            if (ra >= ShadowMemory.DtcmStart && ra < ShadowMemory.DtcmEnd)
                unsupported.Add($"0x{ra:X7}: DTCM, the ARM7 can't read it");
            else if (ra + (uint)bytes <= ShadowMemory.RamSize)
                absolute.Add((ra, bytes));
            else
                unsupported.Add($"0x{ra:X7}: outside DS RAM");
        }
    }

    private readonly record struct PointerPath(uint Root, int[] Offsets);

    /// <summary>
    /// Follows a pointer expression down to a plain memref. Supported: a 32-bit or 24-bit read, an AND mask that
    /// keeps the low 22 bits and clears bit 25 (then (ptr &amp; mask) + offset is the same RAM byte as ptr + offset),
    /// and further AddAddress levels.
    /// </summary>
    private static PointerPath? ResolvePointer(IReadOnlyList<MemRef> memrefs, int index, out string? why)
    {
        why = null;
        if (index < 0 || index >= memrefs.Count)
        {
            why = "AddAddress on a value that isn't a memory read";
            return null;
        }
        var m = memrefs[index];
        if (!m.Modified)
        {
            if (m.RcSize is not (RcConst.Size32 or RcConst.Size24))
            {
                why = $"pointer at 0x{m.Address:X} is read with size {m.RcSize}, not 32 or 24 bits";
                return null;
            }
            return new PointerPath(m.Address, []);
        }
        switch (m.ModifierType)
        {
            case RcConst.OpAnd when m.ModifierOperandType == RcConst.OperandConst:
                uint mask = m.ModifierConst;
                if ((mask & 0x3FFFFF) != 0x3FFFFF || (mask & 0x02000000) != 0)
                {
                    why = $"pointer mask 0x{mask:X} doesn't map DS RAM pointers to RA addresses";
                    return null;
                }
                return ResolvePointer(memrefs, m.Parent, out why);
            case RcConst.OpIndirectRead when m.ModifierOperandType == RcConst.OperandConst:
                if (m.RcSize is not (RcConst.Size32 or RcConst.Size24))
                {
                    why = "an intermediate pointer is read with a size other than 32 or 24 bits";
                    return null;
                }
                var parent = ResolvePointer(memrefs, m.Parent, out why);
                if (parent == null)
                    return null;
                return new PointerPath(parent.Value.Root, [.. parent.Value.Offsets, (int)m.ModifierConst]);
            default:
                why = $"pointer arithmetic (operator {m.ModifierType}) the stub can't follow";
                return null;
        }
    }

    private static Node GetNode(SortedDictionary<uint, Node> roots, uint root, int[] offsets)
    {
        if (!roots.TryGetValue(root, out var node))
            roots[root] = node = new Node { Root = root, Path = [] };
        foreach (int off in offsets)
        {
            if (!node.Children.TryGetValue(off, out var child))
                node.Children[off] = child = new Node { Root = root, Path = [.. node.Path, off] };
            node = child;
        }
        return node;
    }

    private static void Emit(Node node, List<WatchEntry> output, List<WatchEntry> establish)
    {
        output.AddRange(establish);
        // leaves exactly delivered by a child's SET_BASE read are dropped
        var leaves = node.Leaves.Where(l => !(node.Children.ContainsKey(l.Offset) && l.Bytes <= 4)).ToList();
        foreach (var (start, len) in MergeRanges(leaves.Select(l => ((uint)l.Offset, l.Bytes)), 0, signed: true))
            output.Add(WatchEntry.RelativeRead((int)start, len));

        bool first = true;
        foreach (var (off, child) in node.Children)
        {
            // after the first child the base points into that child's subtree: rebuild this node's base
            var childEstablish = first ? new List<WatchEntry>() : [.. Rebuild(node)];
            childEstablish.Add(WatchEntry.RelativeBase(off));
            Emit(child, output, childEstablish);
            first = false;
        }
    }

    private static IEnumerable<WatchEntry> Rebuild(Node node)
    {
        yield return WatchEntry.Base(ShadowMemory.DsRamBase + node.Root);
        foreach (int off in node.Path)
            yield return WatchEntry.RelativeBase(off);
    }

    /// <summary>Merges overlapping and adjacent reads (within maxGap bytes) into ranges, sorted by address.</summary>
    internal static List<(uint Start, int Length)> MergeRanges(IEnumerable<(uint Start, int Length)> reads, int maxGap,
                                                               bool signed = false)
    {
        var sorted = signed
            ? reads.OrderBy(r => (int)r.Start).ToList()
            : reads.OrderBy(r => r.Start).ToList();
        var result = new List<(uint Start, int Length)>();
        foreach (var r in sorted)
        {
            if (result.Count > 0)
            {
                var (s, l) = result[^1];
                long end = (signed ? (long)(int)s : s) + l;
                long rs = signed ? (int)r.Start : r.Start;
                if (rs <= end + maxGap)
                {
                    long newEnd = Math.Max(end, rs + r.Length);
                    result[^1] = (s, (int)(newEnd - (signed ? (int)s : s)));
                    continue;
                }
            }
            result.Add(r);
        }
        return result;
    }

    /// <summary>Merges the two neighbouring ranges with the smallest gap until at most maxCount are left.</summary>
    private static List<(uint Start, int Length)> MergeClosest(List<(uint Start, int Length)> ranges, int maxCount,
                                                               ref int wasted)
    {
        var list = new List<(uint Start, int Length)>(ranges);
        while (list.Count > maxCount)
        {
            int best = 0;
            long bestGap = long.MaxValue;
            for (int i = 0; i + 1 < list.Count; i++)
            {
                long gap = (long)list[i + 1].Start - (list[i].Start + (uint)list[i].Length);
                if (gap < bestGap)
                {
                    bestGap = gap;
                    best = i;
                }
            }
            var a = list[best];
            var b = list[best + 1];
            list[best] = (a.Start, (int)(b.Start + (uint)b.Length - a.Start));
            list.RemoveAt(best + 1);
            wasted += (int)bestGap;
        }
        return list;
    }
}
