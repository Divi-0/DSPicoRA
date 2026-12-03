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

    public long Misses { get; private set; }
    public uint LastMissAddress { get; private set; }
    public HashSet<(uint Address, int Bytes)> MissedReads { get; } = [];

    /// <summary>Misses count only while this is set: after the first frame of the current plan was applied
    /// (rcheevos also reads memory while it loads a set, before any frame arrived).</summary>
    public bool Tracking { get; set; }

    /// <summary>Forget which bytes are known (on a new plan); the values stay.</summary>
    public void ResetKnown()
    {
        Array.Clear(_known);
        MissedReads.Clear();
        Tracking = false;
    }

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
        for (uint a = raAddress, end = raAddress + (uint)buffer.Length; a < end; a++)
        {
            if (Tracking && (_known[a >> 3] & (1 << (int)(a & 7))) == 0)
            {
                Misses++;
                LastMissAddress = raAddress;
                MissedReads.Add((raAddress, buffer.Length));
                return ReadResult.Unknown;
            }
        }
        return ReadResult.Ok;
    }

    public byte[] Snapshot(uint raAddress, int length) => _data.AsSpan((int)raAddress, length).ToArray();
}
