using System.Buffers.Binary;
using DSPicoRA.Companion.Features.Connection;
using DSPicoRA.Companion.Shared.Protocol;

namespace DSPicoRA.Companion.IntegrationTests.Support;

/// <summary>
/// A DS running the rausb stub, in software: 4 MiB of main RAM, the stub's watch-list adoption (RAW1 blocks, and the
/// blocks of RAW2 lists with groups) and frame packet building (same rules as pico-loader/src/rausb/rausb.c), and
/// the info blocks. For the integration tests. Call <see cref="Tick"/> once per simulated VBlank, or
/// <see cref="Start"/> for a 60 Hz timer.
/// </summary>
public sealed class SimulatedDs : IDsLink
{
    public const uint RamBase = 0x02000000;
    /// <summary>The DS-side build version the simulated stub and Connect App report: 0.1.0.</summary>
    public const uint StubVersion = (0 << 16) | (1 << 8) | 0;
    /// <summary>What a RAW2 list may hold on the simulated stub (the real stub's second info block).</summary>
    public const int MaxEntries = 620, MaxGroups = 128;
    public byte[] Ram { get; } = new byte[0x400000];
    private readonly object _lock = new();
    private readonly byte[] _info = new byte[RaProtocol.InfoSize + RaProtocol.Info2Size];
    private readonly byte[] _connectAppInfo = new byte[RaProtocol.InfoSize];
    private readonly bool _longLists;
    private bool _connectApp;
    // the list in use, by group (a RAW1 list is one group), and the magic its packets get
    private WatchEntry[][] _groups = [];
    private uint _frameMagic = RaProtocol.Frame2Magic;
    private int _nextGroup = 1;
    private ushort _listVersion;
    // a RAW2 list arriving
    private ushort _loadingVersion;
    private int _loadingBlocks, _loadingTotal;
    private WatchEntry[] _loadingEntries = [];
    private readonly HashSet<int> _loadedBlocks = [];
    private uint _vblank, _seq;
    private readonly uint _gameCode;
    // delta packets (rausb.c buildFramePacket): each big group's last payload sent, while the budget lasts
    public const int DeltaBytes = 8192, DeltaFullEvery = 64;
    private readonly bool _deltas;
    private bool _deltaOn;
    private readonly bool _maskedBases;
    private byte[]?[] _copies = [];
    private bool[] _copyValid = [];
    private int[] _fullIn = [];
    // the backlog (rausb.c recordBacklog): VBlanks without the card bus still to run, one action (their RAM writes) each;
    // the records of the ones that ran, still to send; the last record's payload (null: the next record is full)
    private readonly bool _backlogs;
    private bool _backlogOn;
    private readonly Queue<Action> _busLost = new();
    private readonly List<byte[]> _records = [];
    private byte[]? _lastRecord;
    private const uint ConnectAppGameCode = 0x41525344; // "DSRA", like dspicora-app
    private Timer? _timer;

    public string PortName => "simulated";
    public event Action<FramePacket>? FrameReceived;
    public event Action<string>? Disconnected;
    /// <summary>Drop every n-th packet (0 = none), to test lost-frame handling.</summary>
    public int DropEvery { get; set; }
    /// <summary>Groups after group 0 that one VBlank sends (the window's time); 0 = all of them.</summary>
    public int GroupsPerTick { get; set; }
    public int BlocksReceived { get; private set; }
    /// <summary>Delta packets sent, and keyframe tunes received (the PC lost track of a group).</summary>
    public int DeltaPackets { get; private set; }
    public int KeyframeTunes { get; private set; }
    /// <summary>The Connect App got the companion's hello (user name, or "" when not logged in).</summary>
    public string? HelloUser { get; private set; }

    /// <param name="connectAppFirst">Start as the Connect App (dspicora.nds); <see cref="HandOver"/> then starts the game.</param>
    /// <param name="longLists">A stub with RAW2 lists (the current one); false: an older stub with one 63-entry block.</param>
    /// <param name="indexedPointers">With <paramref name="longLists"/>: the stub follows indexed pointers (the current one).</param>
    /// <param name="deltas">With <paramref name="longLists"/>: the stub sends delta packets when the list asks (the current one).</param>
    /// <param name="maskedBases">The stub resolves pointers with their masks, as rcheevos does (the current one).</param>
    /// <param name="backlog">With <paramref name="longLists"/>: the stub records group 0 of the VBlanks it can't send and
    /// sends them later, when the list asks (the current one).</param>
    public SimulatedDs(string gameCode, byte[] hash, bool connectAppFirst = false, bool longLists = true,
                       bool indexedPointers = true, bool deltas = true, bool maskedBases = true, bool backlog = true)
    {
        _connectApp = connectAppFirst;
        _longLists = longLists;
        _deltas = longLists && deltas;
        _backlogs = longLists && backlog;
        _maskedBases = maskedBases;
        BinaryPrimitives.WriteUInt32LittleEndian(_connectAppInfo, RaProtocol.InfoMagic);
        BinaryPrimitives.WriteUInt16LittleEndian(_connectAppInfo.AsSpan(4), RaProtocol.StockProtocolVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(_connectAppInfo.AsSpan(6),
            (ushort)(RaProtocol.InfoFeatureConnectApp | RaProtocol.InfoFeatureShortBlock));
        BinaryPrimitives.WriteUInt32LittleEndian(_connectAppInfo.AsSpan(8), ConnectAppGameCode);
        BinaryPrimitives.WriteUInt32LittleEndian(_connectAppInfo.AsSpan(RaProtocol.InfoStubVersionOffset), StubVersion);
        _gameCode = BinaryPrimitives.ReadUInt32LittleEndian(System.Text.Encoding.ASCII.GetBytes(gameCode.PadRight(4)[..4]));
        BinaryPrimitives.WriteUInt32LittleEndian(_info, RaProtocol.InfoMagic);
        BinaryPrimitives.WriteUInt16LittleEndian(_info.AsSpan(4), RaProtocol.StockProtocolVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(_info.AsSpan(6), (ushort)(0x7 | (longLists ? RaProtocol.InfoFeatureLongLists : 0) |
            (longLists && indexedPointers ? RaProtocol.InfoFeatureIndex : 0) | (_deltas ? RaProtocol.InfoFeatureDelta : 0) |
            (maskedBases ? RaProtocol.InfoFeatureMaskedBase : 0) | (_backlogs ? RaProtocol.InfoFeatureBacklog : 0)));
        BinaryPrimitives.WriteUInt32LittleEndian(_info.AsSpan(8), _gameCode);
        hash.AsSpan(0, 16).CopyTo(_info.AsSpan(12));
        BinaryPrimitives.WriteUInt32LittleEndian(_info.AsSpan(RaProtocol.InfoStubVersionOffset), StubVersion);
        if (longLists)
        {
            var info2 = _info.AsSpan(RaProtocol.InfoSize);
            BinaryPrimitives.WriteUInt16LittleEndian(info2, MaxEntries);
            BinaryPrimitives.WriteUInt16LittleEndian(info2[2..], MaxGroups);
            BinaryPrimitives.WriteUInt16LittleEndian(info2[4..], RaProtocol.FramePayloadMax);
            BinaryPrimitives.WriteUInt16LittleEndian(info2[6..], 10);
            BinaryPrimitives.WriteUInt16LittleEndian(info2[8..], 10);
            BinaryPrimitives.WriteUInt16LittleEndian(info2[RaProtocol.Info2DeltaBytesOffset..], (ushort)(_deltas ? DeltaBytes : 0));
            BinaryPrimitives.WriteUInt16LittleEndian(info2[RaProtocol.Info2BacklogBytesOffset..], (ushort)(_backlogs ? BacklogBytes : 0));
        }
    }

    /// <summary>What the simulated stub reports as its queue (it never runs out).</summary>
    public const int BacklogBytes = 1536;

    /// <summary>
    /// The game's ARM9 takes the card slot for the next VBlanks, one per action, each action being that VBlank's RAM
    /// writes (a load, say): the stub sends nothing in them, and with the backlog it records group 0 of each and sends
    /// the records before the next VBlank's packets.
    /// </summary>
    public void LoseTheBusFor(params Action[] vblanks)
    {
        lock (_lock)
            foreach (var writes in vblanks)
                _busLost.Enqueue(writes);
    }

    /// <summary>Backlog records sent so far (one per VBlank recorded).</summary>
    public int BacklogRecordsSent { get; private set; }

    public void Start() => _timer = new Timer(_ => Tick(), null, 0, 16);

    /// <summary>The Connect App returns to Pico Launcher and a game's stub takes over the same port: packet numbers
    /// start again, no watch list, the game's code and info block.</summary>
    public void HandOver()
    {
        lock (_lock)
        {
            _connectApp = false;
            _seq = 0;
            _vblank = 0;
            _groups = [];
            _frameMagic = RaProtocol.Frame2Magic;
            _listVersion = 0;
            _loadingVersion = 0;
            _deltaOn = false;
            _backlogOn = false;
            AssignCopies();
        }
    }

    /// <summary>The console restarts into the same game: packet numbers start again, no watch list.</summary>
    public void Restart() => HandOver();

    /// <summary>The game has been running for <paramref name="frames"/> frames before the port opened (packet numbers).</summary>
    public void AlreadyRunning(uint frames)
    {
        lock (_lock)
        {
            _seq += frames;
            _vblank += frames;
        }
    }

    /// <summary>The VBlank counter the frame packets carry.</summary>
    public uint VBlank
    {
        get
        {
            lock (_lock)
                return _vblank;
        }
    }

    /// <summary>Runs the writes between two VBlanks, so every packet sees all of them or none (a save loading, say).</summary>
    public void InOneFrame(Action writes)
    {
        lock (_lock)
            writes();
    }

    public void Write32(uint dsAddress, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(Ram.AsSpan((int)(dsAddress - RamBase)), value);
    public void Write16(uint dsAddress, ushort value) =>
        BinaryPrimitives.WriteUInt16LittleEndian(Ram.AsSpan((int)(dsAddress - RamBase)), value);
    public void Write8(uint dsAddress, byte value) => Ram[dsAddress - RamBase] = value;

    public void Send(byte[] block)
    {
        lock (_lock)
        {
            BlocksReceived++;
            if (_connectApp && block.Length >= RaProtocol.HelloSize &&
                BinaryPrimitives.ReadUInt32LittleEndian(block) == RaProtocol.HelloMagic)
            {
                _listVersion = BinaryPrimitives.ReadUInt16LittleEndian(block.AsSpan(4)); // echoed like dspicora-app
                HelloUser = System.Text.Encoding.ASCII.GetString(block, RaProtocol.HelloUserOffset, RaProtocol.HelloUserLength)
                    .TrimEnd((char)0);
                return;
            }
            if (block.Length < 8)
                return;
            uint magic = BinaryPrimitives.ReadUInt32LittleEndian(block);
            if (magic == RaProtocol.TuneMagic && block.Length >= RaProtocol.TuneSize && !_connectApp)
            {
                if (BinaryPrimitives.ReadUInt32LittleEndian(block.AsSpan(4)) == RaProtocol.TuneKeyKeyframe)
                {
                    KeyframeTunes++;
                    Array.Clear(_copyValid);
                    _lastRecord = null;
                }
            }
            else if (magic == RaProtocol.Watch2Magic && _longLists && !_connectApp)
                ReceiveListBlock(block);
            else if (magic == RaProtocol.WatchMagic)
                AdoptBlock(block);
        }
    }

    private void AdoptBlock(byte[] block)
    {
        _listVersion = BinaryPrimitives.ReadUInt16LittleEndian(block.AsSpan(4));
        int count = BinaryPrimitives.ReadUInt16LittleEndian(block.AsSpan(6));
        count = Math.Min(count, Math.Min(RaProtocol.WatchMaxEntries, (block.Length - 8) / 8));
        var list = new WatchEntry[count];
        for (int i = 0; i < count; i++)
            list[i] = new WatchEntry(BinaryPrimitives.ReadUInt32LittleEndian(block.AsSpan(8 + 8 * i)),
                BinaryPrimitives.ReadUInt32LittleEndian(block.AsSpan(12 + 8 * i)) & ~RaProtocol.WatchFlagGroup);
        _groups = [list];
        _frameMagic = RaProtocol.Frame2Magic;
        _loadingVersion = 0;
        _deltaOn = false;
        _backlogOn = false;
        AssignCopies();
    }

    // rausb.c decodeList/assignCopy: a copy for each group over RaProtocol.DeltaMinPayload bytes while the budget lasts;
    // the backlog starts over with the list
    private void AssignCopies()
    {
        _records.Clear();
        _lastRecord = null;
        _copies = new byte[]?[_groups.Length];
        _copyValid = new bool[_groups.Length];
        _fullIn = new int[_groups.Length];
        int used = 0;
        for (int g = 0; g < _groups.Length; g++)
        {
            int bytes = Math.Min(_groups[g].Sum(e => e.Size), RaProtocol.FramePayloadMax);
            int words = (bytes + 3) / 4;
            if (_deltaOn && bytes > RaProtocol.DeltaMinPayload && used + 4 * words <= DeltaBytes)
            {
                _copies[g] = new byte[4 * words];
                used += 4 * words;
            }
        }
    }

    private void ReceiveListBlock(byte[] block)
    {
        if (block.Length < RaProtocol.Watch2EntriesOffset)
            return;
        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(block.AsSpan(4));
        int count = BinaryPrimitives.ReadUInt16LittleEndian(block.AsSpan(6));
        int index = block[8], blocks = block[9];
        int total = BinaryPrimitives.ReadUInt16LittleEndian(block.AsSpan(10));
        int first = index * RaProtocol.Watch2BlockEntries;
        if (version == 0 || index >= blocks || total > MaxEntries || first + count > total ||
            block.Length < RaProtocol.Watch2EntriesOffset + 8 * count)
            return;
        if (version != _loadingVersion || blocks != _loadingBlocks || total != _loadingTotal)
        {
            _loadingVersion = version;
            _loadingBlocks = blocks;
            _loadingTotal = total;
            _loadingEntries = new WatchEntry[total];
            _loadedBlocks.Clear();
            _groups = [];
            _listVersion = 0;
            _frameMagic = RaProtocol.Frame3Magic;
        }
        for (int i = 0; i < count; i++)
            _loadingEntries[first + i] = new WatchEntry(
                BinaryPrimitives.ReadUInt32LittleEndian(block.AsSpan(RaProtocol.Watch2EntriesOffset + 8 * i)),
                BinaryPrimitives.ReadUInt32LittleEndian(block.AsSpan(RaProtocol.Watch2EntriesOffset + 4 + 8 * i)));
        _loadedBlocks.Add(index);
        if (_loadedBlocks.Count < blocks)
            return;
        var groups = new List<WatchEntry[]>();
        var current = new List<WatchEntry>();
        foreach (var e in _loadingEntries)
        {
            if (e.StartsGroup && groups.Count + 1 < MaxGroups)
            {
                groups.Add([.. current]);
                current.Clear();
            }
            current.Add(e);
        }
        groups.Add([.. current]);
        _groups = [.. groups];
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(block.AsSpan(RaProtocol.Watch2FlagsOffset));
        _deltaOn = _deltas && (flags & RaProtocol.Watch2FlagDelta) != 0;
        _backlogOn = _backlogs && (flags & RaProtocol.Watch2FlagBacklog) != 0;
        AssignCopies();
        _nextGroup = 1;
        _listVersion = version;
        _loadingVersion = 0;
    }

    /// <summary>One VBlank: group 0's frame packet, then the groups whose turn it is, like sendFramePackets in rausb.c.
    /// A VBlank without the card bus (<see cref="LoseTheBusFor"/>) sends nothing and may record group 0; the next VBlank
    /// with the bus sends the records first.</summary>
    public void Tick()
    {
        var packets = new List<FramePacket>();
        lock (_lock)
        {
            _vblank++;
            if (_busLost.TryDequeue(out var writes))
            {
                writes();
                if (BacklogActive)
                    _records.Add(Record());
                return;
            }
            packets.AddRange(BacklogPackets());
            packets.Add(Packet(0));
            int others = Math.Max(0, _groups.Length - 1);
            if (GroupsPerTick > 0)
                others = Math.Min(others, GroupsPerTick);
            for (int i = 0; i < others; i++)
            {
                int group = _nextGroup;
                _nextGroup = group + 1 < _groups.Length ? group + 1 : 1;
                packets.Add(Packet(group));
            }
        }
        foreach (var packet in packets)
        {
            if (DropEvery > 0 && packet.Seq % (uint)DropEvery == 0)
                continue;
            FrameReceived?.Invoke(packet);
        }
    }

    private bool BacklogActive =>
        _backlogOn && !_connectApp && _listVersion != 0 && _groups.Length > 0 &&
        Math.Min(_groups[0].Sum(e => e.Size), RaProtocol.FramePayloadMax) <= RaProtocol.BacklogGroup0Max;

    // rausb.c recordBacklog: a full record after a gap in the chain, else the changed words against the record before
    // (the stub sends whole chunks; any superset of the changed words is valid)
    private byte[] Record()
    {
        var payload = GroupPayload(0);
        var padded = new byte[(payload.Length + 3) / 4 * 4];
        payload.CopyTo(padded, 0);
        byte[] data = padded;
        bool full = true;
        if (_lastRecord is { } last && last.Length == padded.Length)
        {
            var mask = new byte[RaProtocol.DeltaMaskSize];
            var changed = new List<byte>();
            for (int i = 0; i < padded.Length / 4; i++)
            {
                if (padded.AsSpan(4 * i, 4).SequenceEqual(last.AsSpan(4 * i, 4)))
                    continue;
                mask[i / 8] |= (byte)(1 << (i % 8));
                changed.AddRange(padded.AsSpan(4 * i, 4));
            }
            if (RaProtocol.DeltaMaskSize + changed.Count < padded.Length)
            {
                data = [.. mask, .. changed];
                full = false;
            }
        }
        _lastRecord = padded;
        var record = new byte[RaProtocol.BacklogRecordHeaderSize + data.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(record, _vblank);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(4), (ushort)data.Length);
        record[6] = (byte)(full ? RaProtocol.BacklogRecordFull : 0);
        data.CopyTo(record, RaProtocol.BacklogRecordHeaderSize);
        return record;
    }

    // rausb.c buildBacklogPacket: the queue, oldest first, as many whole records per RAF4 packet as fit
    private List<FramePacket> BacklogPackets()
    {
        var packets = new List<FramePacket>();
        int next = 0;
        while (next < _records.Count)
        {
            var payload = new List<byte>();
            int count = 0;
            while (next < _records.Count && payload.Count + _records[next].Length <= RaProtocol.FramePayloadMax)
            {
                payload.AddRange(_records[next++]);
                count++;
            }
            BacklogRecordsSent += count;
            packets.Add(new FramePacket
            {
                Magic = RaProtocol.Frame4Magic, VBlank = _vblank, Seq = ++_seq, ListVersion = _listVersion,
                GameCodeRaw = _gameCode, Payload = [.. payload], Group = 0, Groups = _groups.Length,
                BacklogRecords = count,
            });
        }
        _records.Clear();
        return packets;
    }

    private FramePacket Packet(int group)
    {
        byte[] wire = GroupPayload(group);
        bool delta = false;
        if (group < _copies.Length && _copies[group] is { } copy)
        {
            // rausb.c buildFramePacket: the changed words against the group's last payload, unless it is time for a
            // full packet or the delta wouldn't be smaller; the copy then holds this payload either way
            var padded = new byte[copy.Length];
            wire.CopyTo(padded, 0);
            if (_copyValid[group] && _fullIn[group] > 0)
            {
                var mask = new byte[RaProtocol.DeltaMaskSize];
                var changed = new List<byte>();
                for (int i = 0; i < copy.Length / 4; i++)
                {
                    if (padded.AsSpan(4 * i, 4).SequenceEqual(copy.AsSpan(4 * i, 4)))
                        continue;
                    mask[i / 8] |= (byte)(1 << (i % 8));
                    changed.AddRange(padded.AsSpan(4 * i, 4));
                }
                if (RaProtocol.DeltaMaskSize + changed.Count < wire.Length)
                {
                    wire = [.. mask, .. changed];
                    delta = true;
                    _fullIn[group]--;
                    DeltaPackets++;
                }
            }
            if (!delta)
                _fullIn[group] = DeltaFullEvery - 1;
            padded.CopyTo(copy, 0);
            _copyValid[group] = true;
        }
        _seq++;
        bool grouped = _frameMagic == RaProtocol.Frame3Magic;
        return new FramePacket
        {
            Magic = _frameMagic, VBlank = _vblank, Seq = _seq, ListVersion = _listVersion,
            GameCodeRaw = _connectApp ? ConnectAppGameCode : _gameCode, Payload = wire,
            Group = group, IsDelta = delta, Groups = grouped ? _groups.Length : 1,
            LoadingVersion = grouped ? _loadingVersion : (ushort)0,
            LoadedBlocks = grouped && _loadingVersion != 0 ? _loadedBlocks.Count : 0,
            LoadBlocks = grouped && _loadingVersion != 0 ? _loadingBlocks : 0,
        };
    }

    // rausb.c buildPayload: the watched bytes of one group
    private byte[] GroupPayload(int group)
    {
        var payload = new List<byte>();
        int left = RaProtocol.FramePayloadMax;
        uint baseValue = 0, index = 0;
        bool baseValid = false, indexValid = false;
        foreach (var e in group < _groups.Length ? _groups[group] : [])
        {
            if (e.AddsIndex)
            {
                baseValid = baseValid && indexValid;
                baseValue = baseValid ? baseValue + index * e.Address : 0;
                continue;
            }
            if (left <= 0)
                break;
            int size = e.Size;
            bool clipped = size > left;
            if (clipped)
                size = left;
            left -= size;
            byte[]? src = null;
            if (!e.Relative)
                src = Source(e.Address, size);
            else if (baseValid)
                src = Source(baseValue + e.Address, size);
            var bytes = src ?? new byte[size];
            payload.AddRange(bytes);
            if (e.SetsBase)
            {
                baseValid = src != null && size == 4 && !clipped;
                baseValue = baseValid ? BinaryPrimitives.ReadUInt32LittleEndian(bytes) : 0;
                // masked bases (rausb.c buildPayload): the DS address of the RA address value & mask
                int bits = (int)((e.SizeWord & RaProtocol.WatchBaseBitsMask) >> RaProtocol.WatchBaseBitsShift);
                if (_maskedBases && baseValid && bits != 0)
                    baseValue = RaProtocol.WatchAddrMin + (bits >= 32 ? baseValue : baseValue & (uint.MaxValue >> (32 - bits)));
            }
            if (e.KeepsIndex)
            {
                indexValid = src != null && !clipped && size is 1 or 2 or 4;
                index = !indexValid ? 0 : size switch
                {
                    1 => bytes[0],
                    2 => BinaryPrimitives.ReadUInt16LittleEndian(bytes),
                    _ => BinaryPrimitives.ReadUInt32LittleEndian(bytes),
                };
            }
        }
        return [.. payload];
    }

    private byte[]? Source(uint address, int size)
    {
        // main RAM, mirrored every 4 MiB up to 0x02FFFFFF like the DS
        if (_connectApp)
        {
            // the Connect App has no game: only its info block
            if (address - RaProtocol.InfoVaddr <= RaProtocol.InfoSize &&
                size <= RaProtocol.InfoSize - (int)(address - RaProtocol.InfoVaddr))
                return _connectAppInfo.AsSpan((int)(address - RaProtocol.InfoVaddr), size).ToArray();
            return new byte[size];
        }
        if (address >= RaProtocol.WatchAddrMin && address < RaProtocol.WatchAddrEnd &&
            (uint)size <= RaProtocol.WatchAddrEnd - address)
        {
            var b = new byte[size];
            for (int i = 0; i < size; i++)
                b[i] = Ram[(address - RamBase + (uint)i) & 0x3FFFFF];
            return b;
        }
        // an older stub has only the first info block
        int infoSize = _longLists ? _info.Length : RaProtocol.InfoSize;
        if (address - RaProtocol.InfoVaddr <= infoSize && size <= infoSize - (int)(address - RaProtocol.InfoVaddr))
            return _info.AsSpan((int)(address - RaProtocol.InfoVaddr), size).ToArray();
        return null;
    }

    public void SimulateDisconnect(string reason) => Disconnected?.Invoke(reason);

    /// <summary>The PC opened the port (again): like the stub after a change of DTR, every group's next packet is full and
    /// the backlog starts over.</summary>
    public void PortOpened()
    {
        lock (_lock)
        {
            Array.Clear(_copyValid);
            _records.Clear();
            _lastRecord = null;
        }
    }

    /// <summary>The DS goes quiet (switched off, lid closed, back in Pico Launcher) while the cart, powered over USB, keeps
    /// the port open: no more frames, no disconnect. <see cref="Start"/> brings the frames back.</summary>
    public void GoQuiet()
    {
        _timer?.Dispose();
        _timer = null;
    }

    public void Dispose() => _timer?.Dispose();
}
