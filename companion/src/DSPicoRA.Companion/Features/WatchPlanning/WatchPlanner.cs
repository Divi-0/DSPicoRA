using System.Buffers.Binary;
using System.Numerics;
using DSPicoRA.Companion.Shared.Protocol;
using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.Features.WatchPlanning;

/// <summary>
/// The watch list for one game, built from the memory references rcheevos holds for its achievements, leaderboards
/// and rich presence, and the way to put each frame's payload back into the <see cref="ShadowMemory"/>.
/// For a stub with RAW2 lists (<see cref="Lists"/>) the list is cut into groups, each sent in a packet of its own:
/// group 0 in every window, the others in turn.
/// </summary>
public sealed class WatchPlan
{
    /// <summary>The list as sent: the first entry of every group after group 0 carries the group flag.</summary>
    public required IReadOnlyList<WatchEntry> Entries { get; init; }
    public int PayloadBytes => Entries.Sum(e => e.Size);
    /// <summary>Distinct reads rcheevos makes: plain addresses, pointer-chain leaves.</summary>
    public int AbsoluteReads { get; init; }
    public int ChainLeaves { get; init; }
    public int ChainRoots { get; init; }
    /// <summary>Memrefs left out because nothing evaluates them now (<see cref="MemRef.InUse"/>).</summary>
    public int NotInUse { get; init; }
    /// <summary>Bytes sent that rcheevos doesn't need (gaps closed by merging, padding, bases set again).</summary>
    public int WastedBytes { get; init; }
    public IReadOnlyList<string> Unsupported { get; init; } = [];
    public IReadOnlyList<string> Notes { get; init; } = [];
    /// <summary>Payload bytes that go out every frame with the stub this plan was made for.</summary>
    public int FastPayloadMax { get; init; } = RaProtocol.FastPayloadMax;
    /// <summary>The stub's RAW2 limits: the plan is a RAW2 list with groups. Null: one RAW1 block.</summary>
    public ListLimits? Lists { get; init; }
    /// <summary>
    /// A list of several groups packed by unit: each achievement and leaderboard has all its reads in one group (or in a
    /// run of groups when it reads more than one holds) and is evaluated when that group, the last of the run, arrives
    /// (<see cref="RcClient.DoGroupFrame"/>). Rich presence and learned reads fill in where they fit (group -1).
    /// Empty: evaluated once per frame on group 0.
    /// </summary>
    public IReadOnlyList<(RcUnitKind Kind, uint Id, int Group)> UnitGroups { get; init; } = [];
    /// <summary>Units whose reads didn't fit one group: they read a run of groups, sent on consecutive frames.</summary>
    public int SplitUnits { get; init; }
    /// <summary>Made for a stub with masked bases (<see cref="WatchPlannerOptions.MaskedBases"/>).</summary>
    public bool MaskedBases { get; init; }
    /// <summary>Reads behind a pointer the plan can't follow (unsupported pointer arithmetic): rcheevos still makes them.</summary>
    public int UnfollowedPointers { get; init; }

    public bool IsLong => Lists != null;
    public bool EvaluatesByGroup => UnitGroups.Count > 0;
    public int MaxEntries => Lists?.MaxEntries ?? RaProtocol.WatchMaxEntries;
    public int GroupCount => Groups.Count;

    /// <summary>The entries of each group (group flags as in <see cref="Entries"/>).</summary>
    public IReadOnlyList<IReadOnlyList<WatchEntry>> Groups => _groups ??= SplitGroups(Entries);
    private IReadOnlyList<IReadOnlyList<WatchEntry>>? _groups;

    public bool FitsStub => FitsList && Groups.All(g => g.Sum(e => e.Size) <= (Lists?.GroupPayload ?? RaProtocol.FramePayloadMax));
    /// <summary>The stub can hold the list. A longer payload only gets clipped (the stub and <see cref="Apply(int, ReadOnlySpan{byte}, ShadowMemory)"/>
    /// agree on that); more entries or groups can't be sent at all.</summary>
    public bool FitsList => Entries.Count <= MaxEntries && (Lists == null || GroupCount <= Lists.MaxGroups);
    /// <summary>The whole list in one packet per frame at 60/s (see <see cref="FastPayloadMax"/>).</summary>
    public bool FitsEveryFrame => GroupCount == 1 && PayloadBytes <= FastPayloadMax;

    private static List<IReadOnlyList<WatchEntry>> SplitGroups(IReadOnlyList<WatchEntry> entries)
    {
        var groups = new List<IReadOnlyList<WatchEntry>>();
        var current = new List<WatchEntry>();
        foreach (var e in entries)
        {
            if (e.StartsGroup)
            {
                groups.Add(current);
                current = [];
            }
            current.Add(e);
        }
        groups.Add(current);
        return groups;
    }

    /// <summary>
    /// Writes a frame payload into the shadow memory, resolving pointer chains exactly like the stub does
    /// (rausb.c buildPayload): the base starts invalid each frame, a SET_BASE entry makes its value the base if it
    /// was read from RAM in full (with a mask, the DS address of value &amp; mask: <see cref="WatchEntry.BaseFrom"/>),
    /// relative entries use base + offset. The index works the same way (KEEP_INDEX), and
    /// an ADD_INDEX entry adds index × its address to the base.
    /// </summary>
    public static void Apply(IReadOnlyList<WatchEntry> entries, ReadOnlySpan<byte> payload, ShadowMemory shadow)
    {
        int ofs = 0;
        uint baseValue = 0, index = 0;
        bool baseValid = false, indexValid = false;
        foreach (var e in entries)
        {
            if (e.AddsIndex)
            {
                baseValid = baseValid && indexValid;
                baseValue = baseValid ? baseValue + index * e.Address : 0;
                continue;
            }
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
                baseValue = baseValid ? e.BaseFrom(BinaryPrimitives.ReadUInt32LittleEndian(bytes)) : 0;
            }
            if (e.KeepsIndex)
            {
                indexValid = readable && !clipped && size is 1 or 2 or 4;
                index = !indexValid ? 0 : size switch
                {
                    1 => bytes[0],
                    2 => BinaryPrimitives.ReadUInt16LittleEndian(bytes),
                    _ => BinaryPrimitives.ReadUInt32LittleEndian(bytes),
                };
            }
        }
    }

    /// <summary>Payload bytes of a group's full packet: its entries' sizes, cut at the stub's payload limit.</summary>
    public int GroupPayloadLength(int group) => group < 0 || group >= GroupCount ? 0
        : Math.Min(Groups[group].Sum(e => e.Size), Lists?.GroupPayload ?? RaProtocol.FramePayloadMax);

    /// <summary>Writes the payload of one group (a RAF3 packet; RAF2 packets carry group 0, the whole list).</summary>
    public void Apply(int group, ReadOnlySpan<byte> payload, ShadowMemory shadow)
    {
        if (group >= 0 && group < GroupCount)
            Apply(Groups[group], payload, shadow);
    }

    public static bool InDsRam(uint address, int size) =>
        address >= RaProtocol.WatchAddrMin && address < RaProtocol.WatchAddrEnd &&
        (uint)size <= RaProtocol.WatchAddrEnd - address;
}

public sealed class WatchPlannerOptions
{
    /// <summary>Entry limit of a RAW1 list (stubs without <see cref="Lists"/>).</summary>
    public int MaxEntries { get; init; } = RaProtocol.WatchMaxEntries;
    /// <summary>Extra absolute reads (RA addresses) learned from shadow misses.</summary>
    public IReadOnlyCollection<(uint Address, int Bytes)> ExtraReads { get; init; } = [];
    /// <summary><see cref="InfoBlock.FastPayloadMax"/> of the connected stub.</summary>
    public int FastPayloadMax { get; init; } = RaProtocol.FastPayloadMax;
    /// <summary><see cref="InfoBlock.Lists"/> of the connected stub: plan a RAW2 list with groups.</summary>
    public ListLimits? Lists { get; init; }
    /// <summary>The stub follows indexed pointers (<see cref="InfoBlock.SupportsIndex"/>); needs <see cref="Lists"/>.</summary>
    public bool IndexedPointers { get; init; }
    /// <summary>The stub resolves pointers with their masks (<see cref="InfoBlock.SupportsMaskedBase"/>): every SET_BASE
    /// entry carries the mask the set applies, so reads behind a null pointer (and any other value) come live, as an
    /// emulator reads them.</summary>
    public bool MaskedBases { get; init; }
    /// <summary>What rc_client evaluates, unit by unit (<see cref="RcClient.GetUnits"/>). With <see cref="Lists"/>, a list
    /// of more than one group is packed by unit (<see cref="WatchPlan.UnitGroups"/>).</summary>
    public IReadOnlyList<RcUnit> Units { get; init; } = [];
}

public static class WatchPlanner
{
    /// <summary>RA addresses below this are the start of main RAM, where the game's ARM9 code begins: a read there is a
    /// null pointer plus an offset (Pokemon SoulSilver on hardware, 2026-12-05: 0x4 to 0x674 behind null table pointers,
    /// index × scale + offset). <see cref="NullTargets"/> reads it once per game.</summary>
    public const uint NullPointerArea = 0x4000;
    /// <summary>Offsets closer than this go into one read of <see cref="NullTargets"/>.</summary>
    private const uint NullTargetGap = 32;

    /// <summary>
    /// A list that reads once what rcheevos sees behind a pointer while it is null: the start of RAM
    /// (<see cref="NullPointerArea"/>) and each offset the plan reads behind a pointer, which a null pointer turns into
    /// an address of its own. On an emulator those reads see the game's bytes there; the stub sends nothing for a read
    /// behind a null pointer, which would leave rcheevos reading 0. Packed into the stub's groups in address order;
    /// what doesn't fit the stub's limits is left out (the start of RAM comes first). Null when the stub takes no RAW2
    /// lists or when the plan follows no pointer.
    /// With masked bases (<see cref="WatchPlannerOptions.MaskedBases"/>) the stub reads behind a null pointer itself,
    /// every frame: then only the start of RAM, and only for pointer arithmetic the plan can't follow
    /// (<see cref="WatchPlan.UnfollowedPointers"/>; Pokémon SoulSilver's "Event Record" leaderboards add two values,
    /// and while one is 0 rcheevos reads the game's code there).
    /// </summary>
    public static WatchPlan? NullTargets(WatchPlan plan)
    {
        if (plan.Lists is not { } lists)
            return null;
        if (plan.MaskedBases ? plan.UnfollowedPointers == 0 : !plan.Entries.Any(e => e.Relative))
            return null;
        var ranges = new List<(uint Start, uint End)> { (0, NullPointerArea) };
        foreach (var e in plan.Entries)
        {
            if (!plan.MaskedBases && e.Relative && !e.AddsIndex && (int)e.Address >= 0 &&
                WatchPlan.InDsRam(ShadowMemory.DsRamBase + e.Address, e.Size))
                ranges.Add((e.Address, e.Address + (uint)e.Size));
        }
        ranges.Sort();
        var merged = new List<(uint Start, uint End)>();
        foreach (var r in ranges)
        {
            if (merged.Count > 0 && r.Start <= merged[^1].End + NullTargetGap)
                merged[^1] = (merged[^1].Start, Math.Max(merged[^1].End, r.End));
            else
                merged.Add(r);
        }

        var entries = new List<WatchEntry>();
        int room = lists.GroupPayload, groups = 1;
        foreach (var (start, end) in merged)
        {
            for (uint a = start; a < end;)
            {
                int length = (int)Math.Min(end - a, (uint)lists.GroupPayload);
                bool startsGroup = entries.Count > 0 && length > room;
                if (startsGroup && groups == lists.MaxGroups || entries.Count == lists.MaxEntries)
                    return new WatchPlan { Entries = entries, Lists = lists, FastPayloadMax = plan.FastPayloadMax };
                if (startsGroup)
                {
                    groups++;
                    room = lists.GroupPayload;
                }
                var entry = WatchEntry.Absolute(ShadowMemory.DsRamBase + a, length);
                entries.Add(startsGroup ? entry.WithGroupStart() : entry);
                room -= length;
                a += (uint)length;
            }
        }
        return new WatchPlan { Entries = entries, Lists = lists, FastPayloadMax = plan.FastPayloadMax };
    }

    /// <summary>
    /// A base the stub can set: a root pointer (no <see cref="Parent"/>), the pointer at parent + <see cref="Offset"/>,
    /// or, with <see cref="Index"/>, the parent's base plus index × <see cref="Scale"/> (no read).
    /// </summary>
    private sealed class Node
    {
        public required uint Root;                // RA address of the root pointer
        public required Node? Parent;
        public int Offset;
        /// <summary>The mask the set applies to the pointer that sets this base (0: none sent, the stub has no masked
        /// bases). Part of the node's identity: the same pointer masked otherwise leads elsewhere for some values.</summary>
        public uint Mask;
        public IndexSource? Index;
        public uint Scale;
        public readonly List<(int Offset, int Bytes)> Leaves = [];
        public readonly SortedDictionary<(int Offset, uint Mask), Node> Children = [];
        public readonly Dictionary<(IndexSource, uint), Node> IndexChildren = [];

        /// <summary>The SET_BASE entry that reads this node's pointer (a root, or one at parent + <see cref="Offset"/>).</summary>
        public WatchEntry BaseEntry() =>
            (Parent == null ? WatchEntry.Base(ShadowMemory.DsRamBase + Root) : WatchEntry.RelativeBase(Offset))
                .WithBaseBits(Mask == 0 ? 0 : BitOperations.TrailingZeroCount(~Mask));
    }

    /// <summary>Where an index is read: an absolute RA address (<see cref="Node"/> null), or Offset behind a base.</summary>
    private sealed record IndexSource(uint Address, Node? Node, int Offset, int Bytes);

    /// <summary>A step below a pointer: the pointer at base + Offset (masked with <see cref="Mask"/>), or with
    /// <see cref="Index"/> base + index × Scale.</summary>
    private readonly record struct Step(int Offset, IndexRead? Index = null, uint Scale = 0, uint Mask = 0);

    /// <summary>An index as the memrefs give it: at an RA address (<see cref="Path"/> null), or Offset behind a pointer.</summary>
    private sealed record IndexRead(uint Address, PointerPath? Path, int Offset, int Bytes);

    public static WatchPlan Build(IReadOnlyList<MemRef> memrefs, WatchPlannerOptions? options = null)
    {
        options ??= new WatchPlannerOptions();
        var unsupported = new List<string>();
        var notes = new List<string>();
        int notUsed = memrefs.Count(m => !m.InUse); // e.g. achievements already unlocked: rcheevos doesn't look at them
        var reads = Collect(memrefs, Enumerable.Range(0, memrefs.Count), options, unsupported);
        foreach (var (address, bytes) in options.ExtraReads)
            AddAbsolute(reads, address, bytes, unsupported);
        reads.DropRootReads();

        // ---- the list: reads closer than a gap merged into one, plain and behind pointers. A RAW2 list starts
        // exact and closes larger gaps only while it has more entries than the stub holds.
        int wasted = 0;
        List<WatchEntry> entries = [];
        foreach (int gap in options.Lists != null ? MergeGaps : [0])
        {
            int gapBytes = 0;
            var (ranges, chain) = Arrange(reads, gap, ref gapBytes);
            wasted = gapBytes;
            entries = options.Lists is { } lists
                ? PlanGroups(ranges, chain, lists, ref wasted)
                : PlanOneBlock(ranges, chain, options.MaxEntries, ref wasted);
            if (entries.Count <= (options.Lists?.MaxEntries ?? options.MaxEntries))
                break;
        }

        // ---- more than one group: pack by unit, so each achievement sees its reads from one moment of the game
        IReadOnlyList<(RcUnitKind, uint, int)> unitGroups = [];
        int splitUnits = 0;
        if (options.Lists is { } limits0 && options.Units.Count > 0 && entries.Any(e => e.StartsGroup))
        {
            // the first gap that fits the stub, else (for the note) the one with the fewest entries. Larger gaps don't
            // always help: they make more units too big for one group.
            List<WatchEntry>? best = null;
            foreach (int gap in UnitMergeGaps)
            {
                int coherentWasted = 0;
                var coherent = PlanByUnit(memrefs, options, limits0, gap, out var groupsOfUnits, out int split,
                                          ref coherentWasted);
                if (coherent.Count <= limits0.MaxEntries && GroupsIn(coherent) <= limits0.MaxGroups)
                {
                    (entries, unitGroups, splitUnits, wasted) = (coherent, groupsOfUnits, split, coherentWasted);
                    best = null;
                    break;
                }
                if (best == null || coherent.Count < best.Count)
                    best = coherent;
            }
            // doesn't fit by unit: the list in rotation, if that fits (else its error)
            if (best != null && entries.Count <= limits0.MaxEntries && GroupsIn(entries) <= limits0.MaxGroups)
                notes.Add($"packed by achievement it needs {best.Count} entries ({GroupsIn(best)} groups), more than " +
                          $"the stub holds: evaluated once per frame on group 0 instead, the other groups in turn");
        }

        entries = AlignReads(entries, options.Lists?.GroupPayload ?? RaProtocol.FramePayloadMax);

        var plan = new WatchPlan
        {
            Entries = entries,
            AbsoluteReads = reads.Absolute.Count,
            ChainLeaves = reads.ChainLeaves,
            ChainRoots = reads.Roots.Count,
            NotInUse = notUsed,
            WastedBytes = wasted,
            Unsupported = unsupported,
            Notes = notes,
            FastPayloadMax = options.FastPayloadMax,
            Lists = options.Lists,
            UnitGroups = unitGroups,
            SplitUnits = splitUnits,
            MaskedBases = options.MaskedBases,
            UnfollowedPointers = reads.UnfollowedPointers,
        };
        int payload = plan.PayloadBytes;
        if (entries.Count > plan.MaxEntries)
            notes.Add($"{entries.Count} entries: more than the stub's {plan.MaxEntries}");
        if (options.Lists is { } limits)
        {
            if (plan.GroupCount > limits.MaxGroups)
                notes.Add($"{plan.GroupCount} groups: more than the stub's {limits.MaxGroups}");
            else if (plan.EvaluatesByGroup)
                notes.Add($"{payload} payload bytes in {plan.GroupCount} groups, packed by achievement: each is evaluated " +
                          "when its group arrives" + (splitUnits > 0 ? $"; {splitUnits} read more than one group holds" : ""));
            else if (plan.GroupCount > 1)
                notes.Add($"{payload} payload bytes in {plan.GroupCount} groups: group 0 every frame, the others in turn");
            else if (payload > options.FastPayloadMax)
                notes.Add($"{payload} payload bytes: more than {options.FastPayloadMax}, so not every frame reaches the PC");
        }
        else if (payload > RaProtocol.FramePayloadMax)
            notes.Add($"{payload} payload bytes: more than the stub's {RaProtocol.FramePayloadMax}, the rest is cut off");
        else if (payload > options.FastPayloadMax)
            notes.Add($"{payload} payload bytes: more than {options.FastPayloadMax}, so not every frame reaches the PC");
        return plan;
    }

    /// <summary>The memory reads some memrefs make: plain reads, and the pointer trees of the chains.</summary>
    private sealed class ReadSet
    {
        public readonly List<(uint Ra, int Bytes)> Absolute = [];
        public readonly SortedDictionary<(uint Root, uint Mask), Node> Roots = [];
        public int ChainLeaves;
        public int UnfollowedPointers;

        /// <summary>Drops plain reads a root SET_BASE entry delivers (the root pointers themselves).</summary>
        public void DropRootReads() =>
            Absolute.RemoveAll(a => Roots.Keys.Any(r => a.Ra >= r.Root && a.Ra + (uint)a.Bytes <= r.Root + 4));
    }

    /// <summary>The reads of the memrefs at <paramref name="indices"/> that are in use. What the stub can't read goes
    /// into <paramref name="unsupported"/> (null: not reported).</summary>
    private static ReadSet Collect(IReadOnlyList<MemRef> memrefs, IEnumerable<int> indices, WatchPlannerOptions options,
                                   List<string>? unsupported)
    {
        var reads = new ReadSet();
        foreach (int i in indices)
        {
            var m = memrefs[i];
            if (!m.InUse)
                continue;
            if (!m.Modified)
            {
                if (m.ValueType == RcConst.ValueTypeNone)
                    continue;
                AddAbsolute(reads, m.Address, RcConst.ReadBytes(m.RcSize), unsupported);
                continue;
            }
            if (m.ModifierType != RcConst.OpIndirectRead)
                continue; // arithmetic on other memrefs: no memory read of its own

            int bytes = RcConst.ReadBytes(m.RcSize);
            if (m.ModifierOperandType != RcConst.OperandConst || m.ModifierMemRef >= 0)
            {
                unsupported?.Add($"memref {m.Index}: AddAddress with a non-constant offset");
                reads.UnfollowedPointers++;
                continue;
            }
            var path = ResolvePointer(memrefs, m.Parent, m.ParentSize, options.IndexedPointers && options.Lists != null,
                                      out string? why);
            if (path == null || !options.MaskedBases && Narrow(path))
            {
                why ??= $"a pointer read with 8 or 16 bits (from 0x{path!.Root:X} on) needs a stub with masked bases";
                unsupported?.Add($"memref {m.Index}: {why}");
                reads.UnfollowedPointers++;
                continue;
            }
            var node = GetNode(reads.Roots, options.MaskedBases ? path : WithoutMasks(path));
            node.Leaves.Add(((int)(path.Add + m.ModifierConst), bytes));
            reads.ChainLeaves++;
        }
        return reads;
    }

    private static void AddAbsolute(ReadSet reads, uint ra, int bytes, List<string>? unsupported)
    {
        if (ra >= ShadowMemory.DtcmStart && ra < ShadowMemory.DtcmEnd)
            unsupported?.Add($"0x{ra:X7}: DTCM, the ARM7 can't read it");
        else if (ra + (uint)bytes <= ShadowMemory.RamSize)
            reads.Absolute.Add((ra, bytes));
        else
            unsupported?.Add($"0x{ra:X7}: outside DS RAM");
    }

    /// <summary>The plain reads as ranges and the chain entries in order, reads closer than <paramref name="gap"/> merged.</summary>
    private static (List<(uint Start, int Length)> Ranges, List<ChainItem> Chain) Arrange(ReadSet reads, int gap,
                                                                                           ref int gapBytes)
    {
        var chain = new List<ChainItem>();
        foreach (var root in reads.Roots.Values)
            Emit(root, chain, new ChainItem(root.BaseEntry(), null, root), gap, ref gapBytes);
        var ranges = MergeRanges(reads.Absolute.Select(a => (a.Ra, a.Bytes)), gap, ref gapBytes);
        return (ranges, chain);
    }

    /// <summary>
    /// A RAW2 list packed by unit. Group 0 (sent every frame) takes the units that read least, as many as fit, so the most
    /// achievements run on every frame. The others follow in an order that keeps units with the same memrefs together,
    /// each group filled while the next unit still fits whole. A unit that reads more than a group holds gets a run of
    /// groups of its own. Rich presence and learned reads come last (group -1: they need no common moment).
    /// </summary>
    private static List<WatchEntry> PlanByUnit(IReadOnlyList<MemRef> memrefs, WatchPlannerOptions options, ListLimits lists,
                                               int gap, out List<(RcUnitKind, uint, int)> unitGroups, out int splitUnits,
                                               ref int wasted)
    {
        int content = lists.GroupPayload - 4, content0 = Group0Payload - 4; // room for the padding entry
        int waste = 0;
        var groupsOfUnits = new List<(RcUnitKind, uint, int)>();
        // units that read the same memrefs (leaderboards often do) are placed once, as one
        var sameReads = options.Units.Where(u => u.Kind != RcUnitKind.RichPresence)
                               .GroupBy(u => string.Join(",", u.MemRefs.Order()))
                               .ToDictionary(g => g.First(), g => g.ToList());
        var evaluated = sameReads.Keys.ToList();
        var alone = evaluated.ToDictionary(u => u, u => PackOne(u.MemRefs, content));
        var chunks = new List<List<WatchEntry>>(); // each one group, or the run of groups of one big unit
        int groupCount = 0;

        // ---- group 0: the smallest units, as many as fit
        var members0 = new HashSet<int>();
        (List<WatchEntry> Entries, int Waste)? group0 = null;
        var inGroup0 = new HashSet<RcUnit>();
        foreach (var u in evaluated.Where(u => alone[u] != null).OrderBy(u => alone[u]!.Value.Entries.Sum(e => e.Size)))
        {
            if (alone[u]!.Value.Entries.Sum(e => e.Size) > content0)
                break;
            var trial = PackOne(members0.Concat(u.MemRefs), content0);
            if (trial == null)
                continue;
            members0.UnionWith(u.MemRefs);
            group0 = trial;
            inGroup0.Add(u);
            Assign(u, 0);
        }
        if (group0 is { Entries.Count: > 0 } packed0)
        {
            var g0 = Compress(members0, packed0, content0);
            chunks.Add(g0.Entries);
            waste += g0.Waste;
        }
        else
            chunks.Add([WatchEntry.Absolute(0, 4)]); // never empty: outside RAM, the stub sends zeros
        groupCount = 1;

        // ---- units too big for one group: runs of groups, shared by units that don't make a run longer (achievements
        // that read the same table, say)
        int split = 0;
        var keys = evaluated.ToDictionary(u => u, u => u.MemRefs.Order().ToArray());
        var runMembers = new HashSet<int>();
        var runUnits = new List<RcUnit>();
        (List<WatchEntry> Entries, int Waste)? currentRun = null;
        foreach (var u in evaluated.Where(u => alone[u] == null).OrderBy(u => keys[u], MemRefOrder.Instance))
        {
            split += sameReads[u].Count;
            var mine = PackRun(u.MemRefs, [], content);
            if (currentRun is { } run)
            {
                var joined = PackRun(runMembers.Concat(u.MemRefs), [], content);
                if (GroupsIn(joined.Entries) <= Math.Max(GroupsIn(run.Entries), GroupsIn(mine.Entries)))
                {
                    runMembers.UnionWith(u.MemRefs);
                    runUnits.Add(u);
                    currentRun = joined;
                    continue;
                }
                CloseRun();
            }
            runMembers.UnionWith(u.MemRefs);
            runUnits.Add(u);
            currentRun = mine;
        }
        CloseRun();

        // ---- the others, in an order that keeps units with the same memrefs together: each into the group that already
        // reads most of what it needs and still has room for it, else into a new one
        var open = new List<OpenGroup>();
        foreach (var u in evaluated.Where(u => !inGroup0.Contains(u) && alone[u] != null)
                                   .OrderBy(u => keys[u], MemRefOrder.Instance))
        {
            OpenGroup? placed = null;
            var byShared = open.Select(g => (Group: g, Shared: u.MemRefs.Count(g.Members.Contains)))
                               .OrderByDescending(c => c.Shared).Take(BestFitCandidates).Select(c => c.Group).ToList();
            var byRoom = open.Except(byShared).OrderBy(g => g.Packed.Entries.Sum(e => e.Size)).Take(BestFitCandidates);
            // the stub's entries run out before its groups do: the group where the unit adds the fewest entries
            (List<WatchEntry> Entries, int Waste) bestTrial = default;
            int bestAdded = alone[u]!.Value.Entries.Count; // what a new group of its own would cost
            foreach (var g in byShared.Concat(byRoom))
            {
                if (PackOne(g.Members.Concat(u.MemRefs), content) is not { } trial)
                    continue;
                int added = trial.Entries.Count - g.Packed.Entries.Count;
                if (added > bestAdded || (added == bestAdded && placed != null))
                    continue;
                bestAdded = added;
                bestTrial = trial;
                placed = g;
            }
            if (placed != null)
                placed.Packed = bestTrial;
            if (placed == null)
            {
                placed = new OpenGroup { Packed = alone[u]!.Value };
                open.Add(placed);
            }
            placed.Members.UnionWith(u.MemRefs);
            placed.Units.Add(u);
        }
        // then two groups become one where everything still fits and it saves entries, smallest groups first
        for (bool merged = true; merged;)
        {
            merged = false;
            foreach (var small in open.OrderBy(g => g.Packed.Entries.Sum(e => e.Size)).ToList())
            {
                foreach (var other in open.Where(g => g != small).OrderBy(g => g.Packed.Entries.Sum(e => e.Size)))
                {
                    if (PackOne(other.Members.Concat(small.Members), content) is not { } trial ||
                        trial.Entries.Count >= other.Packed.Entries.Count + small.Packed.Entries.Count)
                        continue;
                    other.Members.UnionWith(small.Members);
                    other.Units.AddRange(small.Units);
                    other.Packed = trial;
                    open.Remove(small);
                    merged = true;
                    break;
                }
                if (merged)
                    break;
            }
        }
        foreach (var g in open)
        {
            var packed = Compress(g.Members, g.Packed, content);
            chunks.Add(packed.Entries);
            waste += packed.Waste;
            foreach (var u in g.Units)
                Assign(u, groupCount);
            groupCount++;
        }

        // ---- rich presence and learned reads: only what no group reads already (the shadow memory is one for all
        // groups). Rich presence is evaluated with the last group of its own reads: that group reads the pointers above
        // them again, so a pointer and what is behind it come from one moment. With the frames of group 0 (-1) a pointer
        // that another group had just brought in newer pointed where its group hadn't read yet (Pokémon SoulSilver's
        // battle line on hardware, 2026-12-06: misses at every battle start)
        var delivered = new HashSet<int>(members0);
        foreach (var u in evaluated.Where(u => !inGroup0.Contains(u)))
            delivered.UnionWith(u.MemRefs);
        var rest = options.Units.Where(u => u.Kind == RcUnitKind.RichPresence).SelectMany(u => u.MemRefs)
                                .Where(i => !delivered.Contains(i)).ToList();
        int richPresenceGroup = -1;
        if (rest.Count > 0 || options.ExtraReads.Count > 0)
        {
            var (run, runWaste) = CompressRun(rest, options.ExtraReads, PackRun(rest, options.ExtraReads, content), content);
            if (run.Count > 0)
            {
                chunks.Add(run);
                waste += runWaste;
                groupCount += GroupsIn(run);
                if (rest.Count > 0)
                    richPresenceGroup = groupCount - 1;
            }
        }
        foreach (var u in options.Units.Where(u => u.Kind == RcUnitKind.RichPresence))
            groupsOfUnits.Add((u.Kind, u.Id, richPresenceGroup));

        var entries = new List<WatchEntry>();
        for (int c = 0; c < chunks.Count; c++)
            for (int i = 0; i < chunks[c].Count; i++)
                entries.Add(c > 0 && i == 0 ? chunks[c][i].WithGroupStart() : chunks[c][i]);
        unitGroups = groupsOfUnits;
        splitUnits = split;
        wasted += waste;
        return entries;

        // the unit and every other unit that reads the same memrefs
        void Assign(RcUnit unit, int group)
        {
            foreach (var u in sameReads[unit])
                groupsOfUnits.Add((u.Kind, u.Id, group));
        }

        void CloseRun()
        {
            if (currentRun is not { } unpacked || unpacked.Entries.Count == 0)
                return;
            var closing = CompressRun(runMembers, [], unpacked, content);
            chunks.Add(closing.Entries);
            waste += closing.Waste;
            groupCount += GroupsIn(closing.Entries);
            foreach (var u in runUnits)
                Assign(u, groupCount - 1); // evaluated when the last group of the run arrives
            runMembers.Clear();
            runUnits.Clear();
            currentRun = null;
        }

        // the reads of these memrefs as one group of at most `budget` payload bytes (and the bytes in it rcheevos
        // doesn't need), or null if they don't fit; reads closer than `withGap` (default: this plan's gap) merged
        (List<WatchEntry> Entries, int Waste)? PackOne(IEnumerable<int> indices, int budget, int? withGap = null)
        {
            var reads = Collect(memrefs, indices.Distinct(), options, null);
            reads.DropRootReads();
            int gapBytes = 0;
            var (ranges, chain) = Arrange(reads, withGap ?? gap, ref gapBytes);
            var packed = Pack(ranges, chain, budget, budget, out int packWaste);
            return packed.Any(e => e.StartsGroup) ? null : (packed, gapBytes + packWaste);
        }

        // the reads of these memrefs (and extra plain reads) in as many groups as they need, and the bytes in them
        // rcheevos doesn't need
        (List<WatchEntry> Entries, int Waste) PackRun(IEnumerable<int> indices, IEnumerable<(uint Address, int Bytes)> extra,
                                                     int budget, int? withGap = null)
        {
            var reads = Collect(memrefs, indices.Distinct(), options, null);
            foreach (var (address, bytes) in extra)
                AddAbsolute(reads, address, bytes, null);
            reads.DropRootReads();
            int gapBytes = 0;
            var (ranges, chain) = Arrange(reads, withGap ?? gap, ref gapBytes);
            if (ranges.Count == 0 && chain.Count == 0)
                return ([], 0);
            var packed = Pack(ranges, chain, budget, budget, out int packWaste);
            return (packed, gapBytes + packWaste);
        }

        // a finished group again with the larger gap that gives it the fewest entries and still fits: the stub's
        // entries run out before its bytes do, and a group with bytes to spare can close more gaps
        (List<WatchEntry> Entries, int Waste) Compress(IReadOnlyCollection<int> indices, (List<WatchEntry> Entries, int Waste) packed,
                                                       int budget)
        {
            foreach (int larger in UnitMergeGaps.Where(g => g > gap))
                if (PackOne(indices, budget, larger) is { } trial && trial.Entries.Count < packed.Entries.Count)
                    packed = trial;
            return packed;
        }

        // the same for a run of groups, or the last chunk: more merged, as long as it needs no more groups
        (List<WatchEntry> Entries, int Waste) CompressRun(IReadOnlyCollection<int> indices,
                                                          IEnumerable<(uint Address, int Bytes)> extra,
                                                          (List<WatchEntry> Entries, int Waste) packed, int budget)
        {
            foreach (int larger in UnitMergeGaps.Where(g => g > gap))
            {
                var trial = PackRun(indices, extra, budget, larger);
                if (trial.Entries.Count > 0 && trial.Entries.Count < packed.Entries.Count &&
                    GroupsIn(trial.Entries) <= GroupsIn(packed.Entries))
                    packed = trial;
            }
            return packed;
        }
    }

    private static int GroupsIn(IReadOnlyList<WatchEntry> entries) => entries.Count(e => e.StartsGroup) + 1;

    /// <summary>A group being filled by <see cref="PlanByUnit"/>: its units, their memrefs, and its entries so far.</summary>
    private sealed class OpenGroup
    {
        public readonly HashSet<int> Members = [];
        public readonly List<RcUnit> Units = [];
        public (List<WatchEntry> Entries, int Waste) Packed;
    }

    /// <summary>How many groups a unit tries before it opens a new one: this many sharing the most memrefs with it, then
    /// this many with the most room.</summary>
    private const int BestFitCandidates = 4;

    /// <summary>Orders units by their memref indices (sorted ascending), compared in turn: units that share their first
    /// memrefs (a common pointer and its checks, say) end up next to each other.</summary>
    private sealed class MemRefOrder : IComparer<int[]>
    {
        public static readonly MemRefOrder Instance = new();

        public int Compare(int[]? a, int[]? b)
        {
            for (int i = 0; i < Math.Min(a!.Length, b!.Length); i++)
                if (a[i] != b[i])
                    return a[i].CompareTo(b[i]);
            return a.Length.CompareTo(b.Length);
        }
    }

    /// <summary>A pointer: the root pointer's RA address, the steps below it, and a constant <paramref name="Add"/> on
    /// top of the last one (it goes into the offset of the next read). <paramref name="RootMask"/> is what rcheevos keeps
    /// of the root pointer's value: its read size (24 or 32 bits) and an AND mask on it.</summary>
    private sealed record PointerPath(uint Root, Step[] Steps, uint Add = 0, uint RootMask = 0);

    /// <summary>The bits of a pointer read of this size that rcheevos uses.</summary>
    private static uint SizeMask(int rcSize) => rcSize == RcConst.Size24 ? 0xFFFFFFu : 0xFFFFFFFFu;

    /// <summary>
    /// The value a pointer read of this size gives rcheevos, as a mask on the 32-bit word at the pointer's address (the
    /// DS is little-endian): 8, 16, 24 or 32 bits. 0 for a size the stub can't read a pointer with (big-endian, BCD, …).
    /// A pointer read with 8 or 16 bits (Pokémon HeartGold/SoulSilver reads [0xBA8] as 16 bits in some achievements)
    /// is its low byte or half, as on an emulator; only a stub with masked bases follows it (<see cref="Narrow"/>).
    /// </summary>
    private static uint ReadMask(int rcSize) => rcSize switch
    {
        RcConst.Size8 => 0xFFu,
        RcConst.Size16 => 0xFFFFu,
        RcConst.Size24 => 0xFFFFFFu,
        RcConst.Size32 => 0xFFFFFFFFu,
        _ => 0,
    };

    /// <summary>Whether a mask of the path (at any level, also an index's own path) changes a pointer into main RAM:
    /// a pointer read with 8 or 16 bits. Without masked bases the stub uses the whole pointer, so it can't follow one.</summary>
    private static bool Narrow(PointerPath path) =>
        IsNarrow(path.RootMask) ||
        path.Steps.Any(s => IsNarrow(s.Mask) || s.Index is { Path: { } indexPath } && Narrow(indexPath));

    private static bool IsNarrow(uint mask) => mask != 0 && (mask & 0x3FFFFF) != 0x3FFFFF;

    /// <summary>An AND mask on the pointer read last (the root, or the last step that reads one). After an index step
    /// the sum is masked, which the stub can't follow: there it is left out (as before masked bases: right for every
    /// pointer into main RAM).</summary>
    private static PointerPath MaskLast(PointerPath path, uint mask)
    {
        if (path.Steps.Length == 0)
            return path with { RootMask = path.RootMask & mask };
        var last = path.Steps[^1];
        if (last.Index != null)
            return path;
        return path with { Steps = [.. path.Steps[..^1], last with { Mask = last.Mask & mask }] };
    }

    /// <summary>The path for a stub without masked bases: no masks, so pointers that differ only in them share a node.</summary>
    private static PointerPath WithoutMasks(PointerPath path) => path with
    {
        RootMask = 0,
        Steps = [.. path.Steps.Select(s => s with
        {
            Mask = 0,
            Index = s.Index is { Path: { } p } read ? read with { Path = WithoutMasks(p) } : s.Index,
        })],
    };

    /// <summary>
    /// Follows a pointer expression down to a plain memref. Supported: a 32-, 24-, 16- or 8-bit read (the last two only
    /// with masked bases, see <see cref="ReadMask"/>), an AND mask that
    /// keeps the low 22 bits and clears bit 25 (then (ptr &amp; mask) + offset is the same RAM byte as ptr + offset),
    /// a constant added to the pointer (<c>K:ptr+c</c>, or an AddSource chain), further AddAddress levels, and with
    /// <paramref name="indexed"/> a pointer plus an index read times a constant (a table of pointers).
    /// A <c>{recall}</c> arrives here as the memref it recalls. <paramref name="operandSize"/> is the size the memref's
    /// value is read with where it is used (<see cref="MemRef.ParentSize"/>; -1: its own size): what of a pointer counts.
    /// </summary>
    private static PointerPath? ResolvePointer(IReadOnlyList<MemRef> memrefs, int index, int operandSize, bool indexed,
                                               out string? why)
    {
        why = null;
        if (index < 0 || index >= memrefs.Count)
        {
            why = "AddAddress on a value that isn't a memory read";
            return null;
        }
        var m = memrefs[index];
        int size = operandSize >= 0 ? operandSize : m.RcSize;
        if (!m.Modified)
        {
            uint rootMask = ReadMask(size);
            if (rootMask == 0)
            {
                why = $"pointer at 0x{m.Address:X} is read with rcheevos size {size}, not as an 8- to 32-bit value";
                return null;
            }
            return new PointerPath(m.Address, [], RootMask: rootMask);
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
                return ResolvePointer(memrefs, m.Parent, m.ParentSize, indexed, out why) is { } masked
                    ? MaskLast(masked, mask & SizeMask(size)) : null;
            case RcConst.OpIndirectRead when m.ModifierOperandType == RcConst.OperandConst:
                uint stepMask = ReadMask(size);
                if (stepMask == 0)
                {
                    why = $"an intermediate pointer is read with rcheevos size {size}, not as an 8- to 32-bit value";
                    return null;
                }
                var parent = ResolvePointer(memrefs, m.Parent, m.ParentSize, indexed, out why);
                if (parent == null)
                    return null;
                return parent with
                {
                    Steps = [.. parent.Steps, new Step((int)(parent.Add + m.ModifierConst), Mask: stepMask)],
                    Add = 0,
                };
            case RcConst.OpAdd or RcConst.OpAddAccumulator when m.ModifierOperandType == RcConst.OperandConst:
                return Plus(ResolvePointer(memrefs, m.Parent, m.ParentSize, indexed, out why), m.ModifierConst, size);
            case RcConst.OpAdd or RcConst.OpAddAccumulator
                when m.ParentOperandType == RcConst.OperandConst && m.ModifierMemRef >= 0:
                return Plus(ResolvePointer(memrefs, m.ModifierMemRef, m.ModifierSize, indexed, out why), m.ParentConst,
                            size);
            case RcConst.OpAdd or RcConst.OpAddAccumulator when indexed && m.Parent >= 0 && m.ModifierMemRef >= 0:
                // pointer + index × scale, the pointer on either side
                var path = Indexed(m.Parent, m.ParentSize, m.ModifierMemRef, m.ModifierSize) ??
                           Indexed(m.ModifierMemRef, m.ModifierSize, m.Parent, m.ParentSize);
                why = path == null ? "a sum of two values that isn't a pointer plus an index" : null;
                return path;
            default:
                why = $"pointer arithmetic (operator {m.ModifierType}) the stub can't follow";
                return null;
        }

        // the sum read with a smaller size: masked like the pointer itself (the same for every pointer into main RAM)
        static PointerPath? Plus(PointerPath? path, uint add, int size) =>
            path is { } p ? MaskLast(p with { Add = p.Add + add }, SizeMask(size)) : null;

        PointerPath? Indexed(int pointer, int pointerSize, int indexValue, int indexSize)
        {
            var read = ResolveIndex(memrefs, indexValue, indexSize, out uint scale);
            if (read == null)
                return null;
            var p = ResolvePointer(memrefs, pointer, pointerSize, indexed, out _);
            // an 8- or 16-bit value is the index, not the table pointer: the sum is tried both ways round
            if (p != null && Narrow(p))
                return null;
            // the stub has one index: an index behind a pointer is read first, then the base is set from the pointer
            // it is behind. Index steps on that way would overwrite it; the ones that set up the index's own pointer
            // come before it (a base plus a value behind that same base, say)
            if (p == null || (read.Path != null && p.Steps.Any(s => s.Index != null) && !ExtendsWithoutIndex(p, read.Path)))
                return null;
            return p with { Steps = [.. p.Steps, new Step(0, read, scale)] };
        }
    }

    /// <summary>Whether <paramref name="path"/> leads through the pointer <paramref name="prefix"/> leads to (the same
    /// node of the tree) and adds no index step below it: from there the base is set again without touching the index.</summary>
    private static bool ExtendsWithoutIndex(PointerPath path, PointerPath prefix) =>
        path.Steps.Length >= prefix.Steps.Length &&
        SamePath(path with { Steps = path.Steps[..prefix.Steps.Length] }, prefix) &&
        path.Steps.Skip(prefix.Steps.Length).All(s => s.Index == null);

    /// <summary>Whether two paths lead to the same node (what <see cref="GetNode"/> tells nodes apart by; records compare
    /// their step arrays by reference).</summary>
    private static bool SamePath(PointerPath a, PointerPath b) =>
        a.Root == b.Root && a.RootMask == b.RootMask && a.Steps.Length == b.Steps.Length &&
        a.Steps.Zip(b.Steps).All(s => SameStep(s.First, s.Second));

    private static bool SameStep(Step a, Step b) =>
        a.Offset == b.Offset && a.Scale == b.Scale && a.Mask == b.Mask &&
        (a.Index, b.Index) switch
        {
            (null, null) => true,
            ({ } x, { } y) => x.Address == y.Address && x.Offset == y.Offset && x.Bytes == y.Bytes &&
                              (x.Path, y.Path) switch
                              {
                                  (null, null) => true,
                                  ({ } px, { } py) => SamePath(px, py),
                                  _ => false,
                              },
            _ => false,
        };

    /// <summary>
    /// An index as a pointer sum uses it: a 1-, 2- or 4-byte read (plain, or behind a pointer), read as its current
    /// value, optionally times a constant (<paramref name="scale"/>, else 1). <paramref name="operandSize"/> as in
    /// <see cref="ResolvePointer"/>: the size the sum reads it with, which decides how many bytes the index has.
    /// </summary>
    private static IndexRead? ResolveIndex(IReadOnlyList<MemRef> memrefs, int index, int operandSize, out uint scale)
    {
        scale = 1;
        var m = memrefs[index];
        int size = operandSize >= 0 ? operandSize : m.RcSize;
        if (m is { Modified: true, ModifierType: RcConst.OpMult, ModifierOperandType: RcConst.OperandConst, Parent: >= 0,
                   ParentOperandType: RcConst.OperandAddress })
        {
            scale = m.ModifierConst;
            size = m.ParentSize >= 0 ? m.ParentSize : memrefs[m.Parent].RcSize;
            m = memrefs[m.Parent];
        }
        int bytes = size switch { RcConst.Size8 => 1, RcConst.Size16 => 2, RcConst.Size32 => 4, _ => 0 };
        if (bytes == 0)
            return null;
        if (!m.Modified)
            return new IndexRead(m.Address, null, 0, bytes);
        if (m.ModifierType != RcConst.OpIndirectRead || m.ModifierOperandType != RcConst.OperandConst)
            return null;
        var path = ResolvePointer(memrefs, m.Parent, m.ParentSize, true, out _);
        return path == null ? null : new IndexRead(0, path, (int)(path.Add + m.ModifierConst), bytes);
    }

    private static Node GetNode(SortedDictionary<(uint Root, uint Mask), Node> roots, PointerPath path)
    {
        if (!roots.TryGetValue((path.Root, path.RootMask), out var node))
            roots[(path.Root, path.RootMask)] = node = new Node { Root = path.Root, Parent = null, Mask = path.RootMask };
        foreach (var step in path.Steps)
        {
            Node? child;
            if (step.Index is { } read)
            {
                var source = new IndexSource(read.Address, read.Path is { } p ? GetNode(roots, p) : null, read.Offset, read.Bytes);
                if (!node.IndexChildren.TryGetValue((source, step.Scale), out child))
                    node.IndexChildren[(source, step.Scale)] = child =
                        new Node { Root = path.Root, Parent = node, Index = source, Scale = step.Scale };
            }
            else if (!node.Children.TryGetValue((step.Offset, step.Mask), out child))
                node.Children[(step.Offset, step.Mask)] = child =
                    new Node { Root = path.Root, Parent = node, Offset = step.Offset, Mask = step.Mask };
            node = child;
        }
        return node;
    }

    /// <summary>
    /// A chain entry, the node whose base it needs (null: none) and the node whose base it sets (null: none). An
    /// ADD_INDEX entry also needs its index read first (<paramref name="Index"/>): <see cref="Prefix"/> puts that in.
    /// </summary>
    private readonly record struct ChainItem(WatchEntry Entry, Node? Needs, Node? Sets, IndexSource? Index = null);

    /// <summary>The chain entries of a tree, in order. Each child's entry needs its parent's base; where that isn't
    /// the base the entries before leave behind, <see cref="Prefix"/> sets it again when the list is laid out.</summary>
    private static void Emit(Node node, List<ChainItem> output, ChainItem establish, int gap, ref int gapBytes)
    {
        // leaves exactly delivered by a child's SET_BASE read are dropped
        var leaves = node.Leaves.Where(l => !(node.Children.Keys.Any(k => k.Offset == l.Offset) && l.Bytes <= 4)).ToList();
        // a base only indexes behind pointers start from is set again by each of them (reading the index moves it)
        if (leaves.Count > 0 || node.Children.Count > 0 || node.IndexChildren.Values.Any(c => c.Index!.Node == null))
            output.Add(establish);
        foreach (var (start, len) in MergeRanges(leaves.Select(l => ((uint)l.Offset, l.Bytes)), gap, ref gapBytes, signed: true))
            for (int done = 0; done < len; done += MaxEntrySize) // an entry's size has 16 bits
                output.Add(new ChainItem(WatchEntry.RelativeRead((int)start + done, Math.Min(MaxEntrySize, len - done)),
                                         node, null));

        foreach (var child in node.Children.Values)
            Emit(child, output, new ChainItem(child.BaseEntry(), node, child), gap, ref gapBytes);
        foreach (var child in node.IndexChildren.Values)
            Emit(child, output, new ChainItem(WatchEntry.AddIndex(child.Scale), node, child, child.Index), gap, ref gapBytes);
    }

    /// <summary>The longest read behind a pointer in one entry, well within the 16 bits of its size (<see cref="RaProtocol.WatchSizeMask"/>).</summary>
    private const int MaxEntrySize = 0x8000;

    /// <summary>The gaps a RAW2 list may close between reads, tried in turn until it fits the stub's entry limit.</summary>
    private static readonly int[] MergeGaps = [0, 1, 2, 4, 8, 16, 32, 64];

    /// <summary>The same for a list packed by unit, which repeats shared reads in every group that needs them and so has
    /// more entries: it may close larger gaps too.</summary>
    private static readonly int[] UnitMergeGaps = [.. MergeGaps, 128, 256];

    /// <summary>
    /// The entries to put before <paramref name="item"/> when the entries before it leave the base at
    /// <paramref name="established"/>: its index read (an ADD_INDEX entry), and the entries that set the base it needs.
    /// </summary>
    private static List<ChainItem> Prefix(ChainItem item, Node? established)
    {
        if (item.Index == null)
            return item.Needs != null ? Rebuild(item.Needs, established) : [];
        return BaseAndIndex(item.Needs!, item.Index, established);
    }

    /// <summary>
    /// The entries that set the base to <paramref name="node"/> and the index to <paramref name="index"/>, after
    /// entries that leave the base at <paramref name="established"/>. An absolute index goes last (the base may need
    /// indexes of its own); one behind a pointer goes first, since reading it moves the base to that pointer
    /// (<see cref="ResolvePointer"/> only allows that when the way from there to <paramref name="node"/> has no index steps).
    /// </summary>
    private static List<ChainItem> BaseAndIndex(Node node, IndexSource index, Node? established)
    {
        var items = new List<ChainItem>();
        if (index.Node == null)
        {
            items.AddRange(Rebuild(node, established));
            items.Add(new ChainItem(
                WatchEntry.Absolute(ShadowMemory.DsRamBase + index.Address, index.Bytes).WithKeepIndex(), null, null));
            return items;
        }
        items.AddRange(Rebuild(index.Node, established));
        items.Add(new ChainItem(WatchEntry.RelativeRead(index.Offset, index.Bytes).WithKeepIndex(), index.Node, null));
        items.AddRange(Rebuild(node, index.Node));
        return items;
    }

    /// <summary>
    /// The entries that set the base to <paramref name="node"/> after entries that leave it at
    /// <paramref name="established"/>: nothing if that is the node, the levels below it if it is one of the node's
    /// pointers, else the root pointer and each level below.
    /// </summary>
    private static List<ChainItem> Rebuild(Node node, Node? established)
    {
        if (node == established)
            return [];
        if (node.Parent == null)
            return [new ChainItem(node.BaseEntry(), null, node)];
        if (node.Index != null)
        {
            var items = BaseAndIndex(node.Parent, node.Index, established);
            items.Add(new ChainItem(WatchEntry.AddIndex(node.Scale), node.Parent, node));
            return items;
        }
        var path = Rebuild(node.Parent, established);
        path.Add(new ChainItem(node.BaseEntry(), node.Parent, node));
        return path;
    }

    /// <summary>The chain items in order with what each needs put before it (<see cref="Prefix"/>); returns the bytes added.</summary>
    private static int LayOut(List<ChainItem> chain, List<WatchEntry> output)
    {
        int added = 0;
        Node? established = null;
        foreach (var item in chain)
        {
            var prefix = Prefix(item, established);
            foreach (var p in prefix)
                output.Add(p.Entry);
            added += prefix.Sum(p => p.Entry.Size);
            if (prefix.Count > 0)
                established = item.Needs;
            output.Add(item.Entry);
            if (item.Entry.SetsBase || item.Entry.AddsIndex)
                established = item.Sets;
        }
        return added;
    }

    /// <summary>One RAW1 block: plain reads merged down to what fits next to the chain entries.</summary>
    private static List<WatchEntry> PlanOneBlock(List<(uint Start, int Length)> ranges, List<ChainItem> chain,
                                                 int maxEntries, ref int wasted)
    {
        var chainEntries = new List<WatchEntry>();
        LayOut(chain, chainEntries);
        int budget = maxEntries - chainEntries.Count - 1; // keep one entry for padding
        if (ranges.Count > budget && budget > 0)
            ranges = MergeClosest(ranges, budget, ref wasted);
        var entries = new List<WatchEntry>(ranges.Count + chainEntries.Count + 1);
        foreach (var (ra, len) in ranges)
            entries.Add(WatchEntry.Absolute(ShadowMemory.DsRamBase + ra, len));
        entries.AddRange(chainEntries);
        wasted += PadOffMultipleOf64(entries);
        return entries;
    }

    /// <summary>
    /// A RAW2 list: the reads packed into groups of at most the stub's group payload, plain reads first, then the
    /// chains. Reads are split where a group ends; a chain that goes on in the next group sets its base again there.
    /// A list of more than one group keeps group 0 small (<see cref="Group0Payload"/>), so the window still has time for
    /// a group after it. With more entries than the stub holds, plain reads are merged further (closest first).
    /// </summary>
    private static List<WatchEntry> PlanGroups(List<(uint Start, int Length)> ranges, List<ChainItem> chain,
                                               ListLimits lists, ref int wasted)
    {
        int content = lists.GroupPayload - 4; // keep room for the padding entry
        int mergeWasted = 0;
        List<WatchEntry> entries;
        int packWasted;
        for (int round = 0; ; round++)
        {
            entries = Pack(ranges, chain, content, content, out packWasted);
            if (entries.Any(e => e.StartsGroup))
                entries = Pack(ranges, chain, content, Group0Payload - 4, out packWasted);
            if (round >= 32 || entries.Count <= lists.MaxEntries || ranges.Count <= 1)
                break;
            int target = Math.Max(1, ranges.Count - (entries.Count - lists.MaxEntries));
            ranges = MergeClosest(ranges, target, ref mergeWasted);
        }
        wasted += mergeWasted + packWasted;
        return entries;
    }

    /// <summary>
    /// Payload of group 0 when there are more groups: a packet of at most 128 bytes, which the controller sends without
    /// the window waiting for its refill IRQ. Measured on hardware (2026-12-05, window limit 10 lines): a 476-byte group 0
    /// takes ~8 lines to go out, and SoulSilver's other groups then hardly ever went (60 packets/s); after a 120-byte
    /// group 0 the window sent one more 400-byte group every time.
    /// </summary>
    private const int Group0Payload = RaProtocol.FastPayloadMax;

    /// <summary>A read is split at the end of a group only if at least this much of it fits there.</summary>
    private const int MinSplit = 16;

    /// <param name="content">Payload of each group, without room for padding.</param>
    /// <param name="group0Content">The same for group 0.</param>
    private static List<WatchEntry> Pack(List<(uint Start, int Length)> ranges, List<ChainItem> chain, int content,
                                         int group0Content, out int wasted)
    {
        int waste = 0; // not `wasted` itself: local functions can't use an out parameter
        var items = new List<ChainItem>(ranges.Count + chain.Count);
        foreach (var (start, length) in ranges)
            for (int done = 0; done < length; done += content) // whole groups at most, and sizes within 16 bits
                items.Add(new ChainItem(
                    WatchEntry.Absolute(ShadowMemory.DsRamBase + start + (uint)done, Math.Min(content, length - done)),
                    null, null));
        items.AddRange(chain);

        var groups = new List<List<WatchEntry>>();
        var group = new List<WatchEntry>();
        int used = 0;
        Node? established = null; // the base the entries so far in this group leave behind
        foreach (var item in items)
        {
            var entry = item.Entry;
            while (true)
            {
                List<ChainItem> prefix = Prefix(item, established);
                int prefixBytes = prefix.Sum(p => p.Entry.Size);
                int room = (groups.Count == 0 ? group0Content : content) - used - prefixBytes;
                if (entry.Size <= room || (group.Count == 0 && room < MinSplit))
                {
                    AddWithPrefix(entry);
                    used += prefixBytes + entry.Size;
                    if (entry.SetsBase || entry.AddsIndex)
                        established = item.Sets;
                    break;
                }
                if (!entry.SetsBase && room >= MinSplit)
                {
                    var (head, tail) = Split(entry, room);
                    AddWithPrefix(head);
                    entry = tail;
                }
                CloseGroup();

                void AddWithPrefix(WatchEntry e)
                {
                    foreach (var p in prefix)
                        group.Add(p.Entry);
                    waste += prefixBytes;
                    if (prefix.Count > 0)
                        established = item.Needs;
                    group.Add(e);
                }
            }
        }
        if (group.Count > 0 || groups.Count == 0)
            CloseGroup();

        var entries = new List<WatchEntry>();
        for (int g = 0; g < groups.Count; g++)
            for (int i = 0; i < groups[g].Count; i++)
                entries.Add(g > 0 && i == 0 ? groups[g][i].WithGroupStart() : groups[g][i]);
        wasted = waste;
        return entries;

        void CloseGroup()
        {
            waste += PadOffMultipleOf64(group);
            groups.Add(group);
            group = [];
            used = 0;
            established = null;
        }
    }

    /// <summary>
    /// Orders each group so its reads land at payload offsets the stub can copy with words and halfwords. The stub
    /// copies a 1-, 2- or 4-byte read with one load and one store when the read's address and its payload offset are
    /// both aligned to its size, and longer reads by words or halfwords when both allow it; the payload starts word
    /// aligned, so the offset is the sum of the sizes before it. Plain reads move (they don't touch the base or the
    /// index, so the values the chains see stay the same): whole words at word addresses first (the offset stays a
    /// multiple of 4), then even reads at word addresses, then other even reads at even addresses, then the chain
    /// entries in their order, each run of reads behind one base sorted for its offsets (<see cref="OrderChainRuns"/>),
    /// then everything else (odd sizes and addresses; 1-byte reads are fast anywhere). A group
    /// longer than the stub's payload is left as it is: the order decides which bytes the stub cuts off.
    /// </summary>
    internal static List<WatchEntry> AlignReads(List<WatchEntry> entries, int groupPayload)
    {
        var result = new List<WatchEntry>(entries.Count);
        int start = 0;
        while (start < entries.Count)
        {
            int end = start + 1;
            while (end < entries.Count && !entries[end].StartsGroup)
                end++;
            var group = entries.GetRange(start, end - start);
            if (group.Sum(e => e.Size) <= groupPayload)
            {
                group = group.Select(e => e with { SizeWord = e.SizeWord & ~RaProtocol.WatchFlagGroup })
                             .Select((e, i) => (Entry: e, Rank: AlignRank(e), Index: i))
                             .OrderBy(x => x.Rank).ThenBy(x => x.Index)
                             .Select(x => x.Entry).ToList();
                OrderChainRuns(group);
            }
            for (int i = 0; i < group.Count; i++)
                result.Add(start > 0 && i == 0 ? group[i].WithGroupStart() : group[i]);
            start = end;
        }
        return result;
    }

    private static int AlignRank(WatchEntry e)
    {
        bool plain = (e.SizeWord & ~(RaProtocol.WatchSizeMask | RaProtocol.WatchFlagGroup)) == 0;
        if (!plain)
            return 3;
        if (e.Address % 4 == 0 && e.Size % 4 == 0)
            return 0;
        if (e.Address % 4 == 0 && e.Size % 2 == 0)
            return 1;
        if (e.Address % 2 == 0 && e.Size % 2 == 0)
            return 2;
        return 4;
    }

    /// <summary>
    /// Orders each run of reads behind one base (relative entries that set nothing) so the stub copies them with the
    /// fewest main-RAM accesses (<see cref="CopyCost"/>). Their order doesn't change what they read, since the base
    /// stays the same, only where each lands in the payload. Pointer chains (Pokemon SoulSilver reads nothing else) put
    /// most values at odd offsets otherwise. Greedy: at each offset the read that loses least there against its best
    /// offset goes next, the larger one on a tie (a 1-byte value is as fast anywhere, so it can even out an offset).
    /// Bases are taken as word aligned, as heap pointers are: a read's address within its word is its offset's.
    /// </summary>
    internal static void OrderChainRuns(List<WatchEntry> group)
    {
        int offset = 0;
        int i = 0;
        while (i < group.Count)
        {
            if (!IsPlainChainRead(group[i]))
            {
                offset += group[i++].Size;
                continue;
            }
            int end = i;
            while (end < group.Count && IsPlainChainRead(group[end]))
                end++;
            var left = group.GetRange(i, end - i);
            for (; i < end; i++)
            {
                int at = offset;
                var next = left.MinBy(e => (Loss(e, at), -e.Size))!;
                left.Remove(next);
                group[i] = next;
                offset += next.Size;
            }
        }

        static bool IsPlainChainRead(WatchEntry e) =>
            (e.SizeWord & ~(RaProtocol.WatchSizeMask | RaProtocol.WatchFlagGroup)) == RaProtocol.WatchFlagRelative;

        static int Loss(WatchEntry e, int offset)
        {
            int source = (int)(e.Address & 3);
            int best = Enumerable.Range(0, 4).Min(o => CopyCost(o, source, e.Size));
            return CopyCost(offset & 3, source, e.Size) - best;
        }
    }

    /// <summary>
    /// What the stub pays to copy a read of <paramref name="size"/> bytes from <paramref name="source"/> (its address
    /// within a word) to payload <paramref name="offset"/>, in quarters of a main-RAM access. Main RAM is a 16-bit bus for
    /// the arm7: a byte or a halfword is one access (4), a word not much more (5), a word of an ldm/stm burst little (1).
    /// The stub moves a value of up to 4 bytes in the widest pieces each side's alignment allows (3 bytes as bytes), and a
    /// longer read as bytes up to a word offset, then bursts of words (one word more read where the source sits at
    /// another offset within its word), then bytes.
    /// </summary>
    internal static int CopyCost(int offset, int source, int size)
    {
        if (size <= 4)
            return Pieces(source & 3, size) + Pieces(offset & 3, size);
        int lead = -offset & 3;
        int words = (size - lead) / 4;
        int bytes = size - 4 * words;
        return 8 * bytes + 2 * words + (((source + lead) & 3) != 0 ? 5 : 0);

        static int Pieces(int at, int size) => size switch
        {
            1 => 4,
            2 => (at & 1) == 0 ? 4 : 8,
            3 => 12,
            4 => (at & 3) == 0 ? 5 : (at & 1) == 0 ? 8 : 12,
            _ => 0,
        };
    }

    private static (WatchEntry Head, WatchEntry Tail) Split(WatchEntry entry, int headSize)
    {
        uint flags = entry.SizeWord & ~RaProtocol.WatchSizeMask;
        return (new WatchEntry(entry.Address, flags | (uint)headSize),
                new WatchEntry(entry.Address + (uint)headSize, flags | (uint)(entry.Size - headSize)));
    }

    /// <summary>
    /// Keeps the packet length (32 + payload) off multiples of 64: Windows would hold a packet without a short end.
    /// Returns the bytes added.
    /// </summary>
    private static int PadOffMultipleOf64(List<WatchEntry> group)
    {
        if (group.Count == 0 || (RaProtocol.FrameHeaderSize + group.Sum(e => e.Size)) % 64 != 0)
            return 0;
        group.Add(WatchEntry.Absolute(0, 4)); // outside RAM: the stub sends zeros
        return 4;
    }

    /// <summary>Merges overlapping and adjacent reads (within maxGap bytes) into ranges, sorted by address. With
    /// <paramref name="signed"/> (offsets behind a pointer) reads at negative offsets stay apart from those at 0 and up.</summary>
    internal static List<(uint Start, int Length)> MergeRanges(IEnumerable<(uint Start, int Length)> reads, int maxGap,
                                                               bool signed = false)
    {
        int gapBytes = 0;
        return MergeRanges(reads, maxGap, ref gapBytes, signed);
    }

    /// <inheritdoc cref="MergeRanges(IEnumerable{ValueTuple{uint, int}}, int, bool)"/>
    /// <param name="gapBytes">Grows by the bytes of the gaps closed.</param>
    private static List<(uint Start, int Length)> MergeRanges(IEnumerable<(uint Start, int Length)> reads, int maxGap,
                                                              ref int gapBytes, bool signed = false)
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
                // behind a null pointer (base = start of RAM) an entry that begins at a negative offset begins outside
                // RAM, and the stub sends it as zeros: the reads from offset 0 on get one of their own
                bool acrossZero = signed && (int)s < 0 && rs >= 0;
                if (rs <= end + maxGap && !acrossZero)
                {
                    if (rs > end)
                        gapBytes += (int)(rs - end);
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
