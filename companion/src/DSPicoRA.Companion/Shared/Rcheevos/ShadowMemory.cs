namespace DSPicoRA.Companion.Shared.Rcheevos;

/// <summary>
/// The PC's copy of the watched DS memory, in RetroAchievements addresses (RA address a = DS address 0x02000000 + a,
/// for a below 0x1000000; the DS map's "unused" area above 4 MiB is DSi RAM). rcheevos reads from here. Bytes the
/// current watch plan never delivered are "unknown": reading them counts as a miss, which tells the engine its plan
/// is missing an address.
/// </summary>
public sealed class ShadowMemory
{
    public const uint RamSize = 0x1000000;          // RA 0x0000000-0x0FFFFFF -> DS 0x02000000-0x02FFFFFF
    public const uint DtcmStart = 0x1000000, DtcmEnd = 0x1004000; // RA's DTCM region: the ARM7 can't read it
    public const uint DsRamBase = 0x02000000;

    private readonly byte[] _data = new byte[RamSize];
    private readonly byte[] _known = new byte[RamSize / 8];
    /// <summary>Bytes read once for the whole game (<see cref="Fix"/>): known under every plan.</summary>
    private readonly byte[] _fixed = new byte[RamSize / 8];

    public long Misses { get; private set; }
    public uint LastMissAddress { get; private set; }
    public HashSet<(uint Address, int Bytes)> MissedReads { get; } = [];
    /// <summary>Reads of unknown bytes since the last <see cref="CommitMisses"/>: not misses yet, they may come from
    /// memrefs nothing evaluates.</summary>
    private readonly List<(uint Address, int Bytes)> _pending = [];
    public bool HasPendingMisses => _pending.Count > 0;

    /// <summary>Misses count only while this is set: after the first frame of the current plan was applied
    /// (rcheevos also reads memory while it loads a set, before any frame arrived).</summary>
    public bool Tracking { get; set; }

    /// <summary>Forget which bytes are known (on a new plan); the values stay, and so do the fixed bytes.</summary>
    public void ResetKnown()
    {
        Array.Clear(_known);
        MissedReads.Clear();
        _pending.Clear();
        Tracking = false;
    }

    /// <summary>
    /// Keeps bytes already written as known under every plan from now on: what rcheevos reads behind a pointer while
    /// it is null, read from the DS once per game. On an emulator those reads see the game's own bytes there. A 4-byte
    /// read of nothing but such bytes still reads 0: it is most likely the next pointer of a chain whose first pointer is
    /// null, and one made of the game's code sends rcheevos to random addresses (Pokemon Ranger on hardware: 16 learned
    /// reads and 34 misses), maybe outside RAM, where rc_client gives up on the achievement.
    /// </summary>
    public void Fix(uint raAddress, int length)
    {
        if (raAddress >= RamSize || length <= 0)
            return;
        for (uint a = raAddress, end = (uint)Math.Min(RamSize, (ulong)raAddress + (uint)length); a < end; a++)
            _fixed[a >> 3] |= (byte)(1 << (int)(a & 7));
    }

    /// <summary>Forget the fixed bytes (another game).</summary>
    public void ResetFixed() => Array.Clear(_fixed);

    /// <summary>
    /// Counts the reads of unknown bytes since the last call as misses, except those <paramref name="unused"/> says
    /// were made for memrefs nothing evaluates (rcheevos reads every memref each frame, also those of achievements
    /// already unlocked, which the plan leaves out).
    /// </summary>
    public void CommitMisses(Func<(uint Address, int Bytes), bool>? unused)
    {
        foreach (var read in _pending)
        {
            if (unused != null && unused(read))
                continue;
            Misses++;
            LastMissAddress = read.Address;
            MissedReads.Add(read);
        }
        _pending.Clear();
    }

    /// <summary>Whether <see cref="CommitMisses"/> would count a miss now.</summary>
    public bool HasMisses(Func<(uint Address, int Bytes), bool>? unused) =>
        _pending.Any(read => unused == null || !unused(read));

    /// <summary>Forgets the reads of unknown bytes since the last commit: their values weren't used.</summary>
    public void DropPending() => _pending.Clear();

    public void Write(uint raAddress, ReadOnlySpan<byte> bytes)
    {
        if (raAddress >= RamSize || bytes.Length > RamSize - raAddress)
            return;
        bytes.CopyTo(_data.AsSpan((int)raAddress));
        for (uint a = raAddress, end = raAddress + (uint)bytes.Length; a < end; a++)
            _known[a >> 3] |= (byte)(1 << (int)(a & 7));
    }

    public enum ReadResult { Ok, Unknown, Unreadable }

    /// <summary>The read callback of rcheevos. Unknown bytes read as their last value (zeros at first).</summary>
    public ReadResult Read(uint raAddress, Span<byte> buffer)
    {
        if (raAddress >= DtcmStart)
        {
            buffer.Clear();
            return ReadResult.Unreadable;
        }
        if (raAddress >= RamSize || buffer.Length > RamSize - raAddress)
        {
            buffer.Clear();
            return ReadResult.Unreadable;
        }
        _data.AsSpan((int)raAddress, buffer.Length).CopyTo(buffer);
        bool fixedOnly = buffer.Length == 4; // see Fix
        for (uint a = raAddress, end = raAddress + (uint)buffer.Length; a < end; a++)
        {
            int bit = 1 << (int)(a & 7);
            if ((_known[a >> 3] & bit) != 0)
                fixedOnly = false;
            else if ((_fixed[a >> 3] & bit) == 0)
            {
                if (Tracking)
                {
                    _pending.Add((raAddress, buffer.Length));
                    return ReadResult.Unknown;
                }
                fixedOnly = false;
            }
        }
        if (fixedOnly)
            buffer.Clear();
        return ReadResult.Ok;
    }

    public byte[] Snapshot(uint raAddress, int length) => _data.AsSpan((int)raAddress, length).ToArray();
}
