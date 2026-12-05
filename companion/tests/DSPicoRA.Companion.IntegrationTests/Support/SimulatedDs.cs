using System.Buffers.Binary;
using DSPicoRA.Companion.Features.Connection;
using DSPicoRA.Companion.Shared.Protocol;

namespace DSPicoRA.Companion.IntegrationTests.Support;

/// <summary>
/// A DS running the rausb stub, in software: 4 MiB of main RAM, the stub's watch-list adoption and frame packet
/// building (same rules as pico-loader/src/rausb/rausb.c), and the info block. For the integration tests.
/// Call <see cref="Tick"/> once per simulated VBlank, or <see cref="Start"/> for a 60 Hz timer.
/// </summary>
public sealed class SimulatedDs : IDsLink
{
    public const uint RamBase = 0x02000000;
    /// <summary>The DS-side build version the simulated stub and Connect App report: 0.1.0.</summary>
    public const uint StubVersion = (0 << 16) | (1 << 8) | 0;
    public byte[] Ram { get; } = new byte[0x400000];
    private readonly object _lock = new();
    private readonly byte[] _info = new byte[RaProtocol.InfoSize];
    private readonly byte[] _connectAppInfo = new byte[RaProtocol.InfoSize];
    private bool _connectApp;
    private WatchEntry[] _list = [];
    private ushort _listVersion;
    private uint _vblank, _seq;
    private readonly uint _gameCode;
    private const uint ConnectAppGameCode = 0x41525344; // "DSRA", like dspicora-app
    private Timer? _timer;

    public string PortName => "simulated";
    public event Action<FramePacket>? FrameReceived;
    public event Action<string>? Disconnected;
    /// <summary>Drop every n-th packet (0 = none), to test lost-frame handling.</summary>
    public int DropEvery { get; set; }
    public int BlocksReceived { get; private set; }
    /// <summary>The Connect App got the companion's hello (user name, or "" when not logged in).</summary>
    public string? HelloUser { get; private set; }

    /// <param name="connectAppFirst">Start as the Connect App (dspicora.nds); <see cref="HandOver"/> then starts the game.</param>
    public SimulatedDs(string gameCode, byte[] hash, bool connectAppFirst = false)
    {
        _connectApp = connectAppFirst;
        BinaryPrimitives.WriteUInt32LittleEndian(_connectAppInfo, RaProtocol.InfoMagic);
        BinaryPrimitives.WriteUInt16LittleEndian(_connectAppInfo.AsSpan(4), RaProtocol.StockProtocolVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(_connectAppInfo.AsSpan(6),
            (ushort)(RaProtocol.InfoFeatureConnectApp | RaProtocol.InfoFeatureShortBlock));
        BinaryPrimitives.WriteUInt32LittleEndian(_connectAppInfo.AsSpan(8), ConnectAppGameCode);
        BinaryPrimitives.WriteUInt32LittleEndian(_connectAppInfo.AsSpan(RaProtocol.InfoStubVersionOffset), StubVersion);
        _gameCode = BinaryPrimitives.ReadUInt32LittleEndian(System.Text.Encoding.ASCII.GetBytes(gameCode.PadRight(4)[..4]));
        BinaryPrimitives.WriteUInt32LittleEndian(_info, RaProtocol.InfoMagic);
        BinaryPrimitives.WriteUInt16LittleEndian(_info.AsSpan(4), RaProtocol.StockProtocolVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(_info.AsSpan(6), 0x7);
        BinaryPrimitives.WriteUInt32LittleEndian(_info.AsSpan(8), _gameCode);
        hash.AsSpan(0, 16).CopyTo(_info.AsSpan(12));
        BinaryPrimitives.WriteUInt32LittleEndian(_info.AsSpan(RaProtocol.InfoStubVersionOffset), StubVersion);
    }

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
            _list = [];
            _listVersion = 0;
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
            if (block.Length < 8 || BinaryPrimitives.ReadUInt32LittleEndian(block) != RaProtocol.WatchMagic)
                return;
            _listVersion = BinaryPrimitives.ReadUInt16LittleEndian(block.AsSpan(4));
            int count = BinaryPrimitives.ReadUInt16LittleEndian(block.AsSpan(6));
            count = Math.Min(count, Math.Min(RaProtocol.WatchMaxEntries, (block.Length - 8) / 8));
            _list = new WatchEntry[count];
            for (int i = 0; i < count; i++)
                _list[i] = new WatchEntry(BinaryPrimitives.ReadUInt32LittleEndian(block.AsSpan(8 + 8 * i)),
                    BinaryPrimitives.ReadUInt32LittleEndian(block.AsSpan(12 + 8 * i)));
        }
    }

    /// <summary>One VBlank: builds and "sends" a frame packet like sendFramePacket in rausb.c.</summary>
    public void Tick()
    {
        FramePacket packet;
        lock (_lock)
        {
            _vblank++;
            var payload = new List<byte>();
            int left = RaProtocol.FramePayloadMax;
            uint baseValue = 0;
            bool baseValid = false;
            foreach (var e in _list)
            {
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
                }
            }
            _seq++;
            packet = new FramePacket
            {
                Magic = RaProtocol.Frame2Magic, VBlank = _vblank, Seq = _seq, ListVersion = _listVersion,
                GameCodeRaw = _connectApp ? ConnectAppGameCode : _gameCode, Payload = payload.ToArray(),
            };
        }
        if (DropEvery > 0 && packet.Seq % (uint)DropEvery == 0)
            return;
        FrameReceived?.Invoke(packet);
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
        if (address - RaProtocol.InfoVaddr <= RaProtocol.InfoSize &&
            size <= RaProtocol.InfoSize - (int)(address - RaProtocol.InfoVaddr))
            return _info.AsSpan((int)(address - RaProtocol.InfoVaddr), size).ToArray();
        return null;
    }

    public void SimulateDisconnect(string reason) => Disconnected?.Invoke(reason);

    /// <summary>The DS goes quiet (switched off, lid closed, back in Pico Launcher) while the cart, powered over USB, keeps
    /// the port open: no more frames, no disconnect. <see cref="Start"/> brings the frames back.</summary>
    public void GoQuiet()
    {
        _timer?.Dispose();
        _timer = null;
    }

    public void Dispose() => _timer?.Dispose();
}
