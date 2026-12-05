using System.Diagnostics;
using System.IO.Abstractions;
using DSPicoRA.Companion.Features.Achievements;
using DSPicoRA.Companion.Features.Connection;
using DSPicoRA.Companion.Features.Settings;
using DSPicoRA.Companion.Features.WatchPlanning;
using DSPicoRA.Companion.Shared.Http;
using DSPicoRA.Companion.Shared.Protocol;
using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.Features.Engine;

public enum EngineState
{
    /// <summary>No DSpico port yet (DS off, no game with the stub running, cable).</summary>
    WaitingForDs,
    /// <summary>Port open, asking the stub for its info block (game hash).</summary>
    ReadingInfo,
    /// <summary>The Connect App (dspicora.nds) runs on the DS: it returns to Pico Launcher, and the next game started
    /// there connects without a new USB setup.</summary>
    ConnectAppRunning,
    WaitingForLogin,
    LoadingGame,
    /// <summary>Achievements are evaluated every frame.</summary>
    Running,
    /// <summary>RetroAchievements doesn't know this ROM hash, or the set has no achievements.</summary>
    NoGame,
    Error,
}

public sealed record LinkStats(
    long Packets, long Lost, double PacketsPerSecond, long FramesEvaluated,
    uint SkipOwner, uint SkipLock, uint SkipHost, long Resyncs,
    ushort ListVersion, long Misses, int UnreadableReads);

/// <param name="Hardcore">The mode the user chose (the switch).</param>
/// <param name="HardcorePending">Hardcore is chosen but the current game runs in Casual: it was switched on mid-game, or the
/// game was already running when the companion first saw it. Hardcore starts when the game is restarted on the DS.</param>
/// <param name="LinkLost">A game is running but no frame has arrived for <see cref="CompanionEngine.LinkLostAfter"/>.</param>
/// <param name="LastFrameAt">When the last frame arrived (local time), while <paramref name="LinkLost"/>.</param>
public sealed record EngineStatus(
    EngineState State, string Message, string? Port, InfoBlock? Info, RcUser? User, RcGame? Game,
    WatchPlan? Plan, string? RichPresence, LinkStats Stats, bool Hardcore = CompanionSettings.DefaultHardcore, bool HardcorePending = false,
    bool LinkLost = false, DateTime? LastFrameAt = null)
{
    /// <summary>The mode unlocks count in right now (or will, for the next game).</summary>
    public bool HardcoreActive => Hardcore && !HardcorePending;
}

/// <summary>
/// The companion: talks to the stub (serial port), to RetroAchievements (rcheevos rc_client) and evaluates every
/// frame packet. All work runs on <see cref="Thread"/>; events are raised there too, so UIs must dispatch.
/// </summary>
public sealed class CompanionEngine : IDisposable
{
    private static readonly TimeSpan InfoRetry = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ListRetry = TimeSpan.FromSeconds(2);
    /// <summary>A running game that sends no frame for this long has lost its link: the DS is off, asleep (lid closed) or
    /// back in Pico Launcher, while the cart, powered over USB, keeps the port open. Also the window frames/s counts over.</summary>
    public static readonly TimeSpan LinkLostAfter = TimeSpan.FromSeconds(2);
    private const int InfoRetries = 10;
    /// <summary>A set that fails to load is tried this many more times, <see cref="LoadRetryDelay"/> apart, before the
    /// error shows. Then the engine waits for a new game start, a reconnect or a new login: no request loop on dorequest.php.</summary>
    private const int LoadRetries = 3;
    private static readonly TimeSpan LoadRetryDelay = TimeSpan.FromSeconds(1);
    private const int MaxLearnedReads = 16;
    /// <summary>The start of the error for a watch list the DS can't take (more entries than one watch block holds).</summary>
    public const string SetTooBigPrefix = "This achievement set needs ";

    private readonly CompanionSettings _settings;
    private readonly Func<string, IDsLink> _linkFactory;
    // a port open in progress on the thread pool (TryConnect); set once the engine shuts down (a late open is closed)
    private bool _opening;
    private volatile bool _closed;
    // the port the last open failed on, for the status while there is no link ("There's no COM3 on this PC")
    private string? _failedPort;
    private readonly Func<string?> _findPort;
    private readonly IRaApiClient _api;
    private readonly RaUserAgent _userAgent;
    private readonly IFileSystem _fileSystem;
    private readonly ShadowMemory _shadow = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private Timer? _timer;
    private RcClient? _rc;

    private IDsLink? _link;
    private EngineState _state = EngineState.WaitingForDs;
    private string _message = "Waiting for the DS";
    private InfoBlock? _info;
    private string? _loadedHash;
    private WatchPlan? _plan;
    private ushort _version;
    private ushort _infoVersion, _planVersion, _helloVersion;
    private TimeSpan _helloSentAt;
    private TimeSpan _infoSentAt, _planSentAt, _lastPlanFrame, _lastFrame, _lastConnectTry, _lastStatus, _lastLearn, _lastRichPresence;
    private int _infoTries;
    // the Error came from the info timeout: the stub's next answer to the info request starts over (OnFrame)
    private bool _infoTimedOut;
    // failed loads of the current set so far, and when the next try is due (null: none planned)
    private int _loadFailures;
    private TimeSpan? _loadRetryAt;
    private uint? _lastSeq;
    private uint _lastGameCode;
    private long _packets, _lost, _framesEvaluated;
    private readonly Queue<TimeSpan> _recent = new();
    private FramePacket? _lastPacket;
    private string? _richPresence;
    private readonly HashSet<(uint Address, int Bytes)> _learned = [];
    private bool _loginBusy;
    // the locked achievements' Measured progress as last published (the list follows it without indicator events)
    private readonly Dictionary<uint, string> _shownProgress = [];
    private TimeSpan _lastProgress;
    private static readonly TimeSpan ProgressRefresh = TimeSpan.FromSeconds(1);
    // Hardcore needs a fresh game start (an RA rule): when the current stub session began, if the companion saw
    // it begin (a stub restart on an open port, or a first packet with a low sequence number); null if it was already running
    private TimeSpan? _sessionStart;
    /// <summary>A first packet up to this sequence number (about 5 s of frames) counts as the start of the stub session.</summary>
    private const uint FreshSeqLimit = 300;
    /// <summary>A set that starts loading later than this after the session began (waiting for a login) can't go hardcore:
    /// the game ran that long without evaluation.</summary>
    private static readonly TimeSpan HardcoreStartWindow = TimeSpan.FromSeconds(15);

    public EngineThread Thread { get; }

    public event Action<EngineStatus>? StatusChanged;
    public event Action<IReadOnlyList<RcAchievement>>? AchievementsChanged;
    /// <summary>
    /// The same list with fresh Measured progress, raised at most once a second while a game runs and only when some
    /// locked achievement's progress changed. rc_client raises progress indicator events for one achievement at a time
    /// (the one that moved last); this keeps every row of the list current.
    /// </summary>
    public event Action<IReadOnlyList<RcAchievement>>? AchievementProgressChanged;
    /// <summary>The loaded game's leaderboards (empty when no game is loaded).</summary>
    public event Action<IReadOnlyList<RcLeaderboard>>? LeaderboardsChanged;
    public event Action<RcEvent>? Notification;
    /// <summary>The server's answer to an unlock: achievement id, accepted, error text (engine thread).</summary>
    public event Action<uint, bool, string?>? AwardAnswered;
    public event Action<string>? LogLine;
    /// <summary>The loaded game's player count from RA (game id, players), for the list's unlock counts.</summary>
    public event Action<uint, uint>? PlayersTotalChanged;

    /// <param name="api">The RetroAchievements API (the typed client from <see cref="CompanionServices"/>).</param>
    /// <param name="userAgent">The app's User-Agent: the stub's version goes into it.</param>
    /// <param name="fileSystem">The app's file system (Debug builds save set data through it).</param>
    /// <param name="linkFactory">Opens a port by name; default: the serial port.</param>
    /// <param name="findPort">Returns the port to use now, or null; default: the settings' port or auto-detect.</param>
    public CompanionEngine(CompanionSettings settings, IRaApiClient api, RaUserAgent userAgent, IFileSystem fileSystem,
        Func<string, IDsLink>? linkFactory = null, Func<string?>? findPort = null)
    {
        _settings = settings;
        _api = api;
        _userAgent = userAgent;
        _fileSystem = fileSystem;
        _linkFactory = linkFactory ?? (name => new DsLink(name));
        _findPort = findPort ?? (() => _settings.PortName ?? DsPorts.FindDsPico());
        _version = (ushort)((DateTimeOffset.UtcNow.ToUnixTimeSeconds() & 0x3FFF) | 0x4000); // never reused across runs
        Thread = new EngineThread("DSPicoRA engine");
        Thread.UnhandledException += ex => Log($"engine error: {ex}");
    }

    public string UserAgent => _userAgent.Current;

    public void Start() => Thread.Post(() =>
    {
        _rc = new RcClient(Thread.Post, _api, _userAgent, _shadow, _fileSystem);
        _rc.Log += Log;
        _rc.EventRaised += OnRcEvent;
        _rc.AwardAnswered += (id, ok, error) =>
        {
            Log(ok ? $"Unlock {id} accepted by RetroAchievements" : $"Unlock {id} not accepted: {error}");
            AwardAnswered?.Invoke(id, ok, error);
        };
        if (!string.IsNullOrEmpty(_settings.Host))
            _rc.SetHost(_settings.Host);
        Log($"{_rc.UserAgent}");
        _timer = new Timer(_ => Thread.Post(Tick), null, 100, 100);
        // no automatic login: the token is never stored, so each start begins logged out (CompanionSettings)
        PublishStatus();
    });

    public void Dispose()
    {
        _closed = true;
        _timer?.Dispose();
        try
        {
            Thread.Invoke(() =>
            {
                CloseLink("shutting down");
                _rc?.Dispose();
                _rc = null;
                return true;
            }).Wait(3000);
        }
        catch (AggregateException) { /* engine already gone */ }
        Thread.Dispose();
    }

    // ---------------- user actions (any thread)

    public Task<RcResult> LoginAsync(string username, string password) => Thread.Invoke(async () =>
    {
        if (_rc == null)
            return new RcResult(-1, "engine not started");
        _loginBusy = true;
        try
        {
            var r = await _rc.LoginWithPasswordAsync(username, password);
            await AfterLogin(r);
            return r;
        }
        finally
        {
            _loginBusy = false;
        }
    });

    public Task LogoutAsync() => Thread.Invoke(() =>
    {
        _rc?.Logout(); // drops the in-memory token; nothing on disk holds one
        _loadedHash = null;
        _plan = null;
        if (_state == EngineState.ConnectAppRunning)
            SendHello(); // the Connect App shows who is logged in
        else if (_link != null)
            SetState(EngineState.WaitingForLogin, "Logged out");
        PublishStatus();
        AchievementsChanged?.Invoke([]);
        LeaderboardsChanged?.Invoke([]);
        return true;
    });

    /// <summary>Use this port (null = auto-detect). Closes the current connection.</summary>
    public void SetPort(string? portName) => Thread.Post(() =>
    {
        _settings.PortName = portName;
        _settings.Save();
        CloseLink("port changed");
    });

    /// <summary>
    /// The mode switch (saved in the settings). Casual applies at once, also mid-game (RA allows hardcore → Casual at any
    /// time). Hardcore applies at once while no game is loaded; with a game loaded the game keeps running in Casual and
    /// Hardcore starts when it is restarted on the DS (RA: Casual → hardcore never mid-session, only with a full reset).
    /// Returns true when Hardcore is chosen and waits for that restart.
    /// </summary>
    public Task<bool> SetHardcoreAsync(bool hardcore) => Thread.Invoke(() =>
    {
        bool gameUp = _loadedHash != null || _state == EngineState.LoadingGame;
        bool pending = hardcore && gameUp && _rc?.Hardcore != true;
        if (_settings.Hardcore == hardcore)
            return pending;
        _settings.Hardcore = hardcore;
        _settings.Save();
        if (!hardcore)
        {
            bool wasHardcore = _rc?.Hardcore == true;
            _rc?.SetHardcore(false);
            Log(gameUp && wasHardcore ? "Mode: Casual for the rest of this game" : "Mode: Casual");
            if (gameUp && wasHardcore)
                PublishLists(); // unlocked states and leaderboards follow the mode
        }
        else
            Log(gameUp
                ? "Mode: Hardcore from the next game start. This game stays Casual until it is restarted on the DS"
                : "Mode: Hardcore");
        PublishStatus();
        return pending;
    });

    public Task<IReadOnlyList<RcAchievement>> GetAchievementsAsync() =>
        Thread.Invoke(() => (IReadOnlyList<RcAchievement>)(_rc?.GetAchievements() ?? []));

    public Task<EngineStatus> GetStatusAsync() => Thread.Invoke(BuildStatus);

    /// <summary><paramref name="count"/> entries of a leaderboard from rank position <paramref name="first"/> (1-based):
    /// one r=lbinfo request, as rc_client makes it for any client's leaderboard view.</summary>
    public Task<(RcResult Result, RcLeaderboardEntries? Entries)> FetchLeaderboardEntriesAsync(uint leaderboardId, uint first,
        uint count) => Thread.Invoke(() => _rc == null
        ? Task.FromResult<(RcResult, RcLeaderboardEntries?)>((new RcResult(-1, "engine not started"), null))
        : _rc.FetchLeaderboardEntriesAsync(leaderboardId, first, count));

    /// <summary><paramref name="count"/> entries of a leaderboard around the logged-in user (one r=lbinfo request).</summary>
    public Task<(RcResult Result, RcLeaderboardEntries? Entries)> FetchLeaderboardEntriesAroundUserAsync(uint leaderboardId,
        uint count) => Thread.Invoke(() => _rc == null
        ? Task.FromResult<(RcResult, RcLeaderboardEntries?)>((new RcResult(-1, "engine not started"), null))
        : _rc.FetchLeaderboardEntriesAroundUserAsync(leaderboardId, count));

    /// <summary>The current shadow-memory bytes at an RA address (what rcheevos sees), for diagnostics.</summary>
    public Task<byte[]> PeekAsync(uint raAddress, int length) => Thread.Invoke(() => _shadow.Snapshot(raAddress, length));

    // ---------------- login

    private async Task AfterLogin(RcResult r)
    {
        var user = _rc?.User;
        if (r.Ok && user != null)
        {
            _settings.Username = user.Username; // the username only: the token stays in memory
            _settings.Save();
            Log($"Logged in as {user.DisplayName} (hardcore score {user.Score}, Casual score {user.ScoreSoftcore})");
            if (_state == EngineState.ConnectAppRunning)
                SendHello();
            if (_info != null && _state == EngineState.WaitingForLogin)
                await LoadGameAsync(_info);
        }
        PublishStatus();
    }

    // ---------------- link

    private void Tick()
    {
        var now = _clock.Elapsed;
        if (_link == null)
        {
            if (now - _lastConnectTry > TimeSpan.FromSeconds(1))
            {
                _lastConnectTry = now;
                TryConnect();
            }
        }
        else
        {
            if (_state == EngineState.ReadingInfo && now - _infoSentAt > InfoRetry)
            {
                if (_infoTries >= InfoRetries)
                {
                    SetState(EngineState.Error,
                        _lastPacket == null
                            ? "The port is open but no frame packets arrive. Start dspicora.nds on the DS, then the game."
                            : "The stub doesn't answer the info request (old loader without protocol 2?)");
                    _infoSentAt = now; // check again later
                    _infoTries = InfoRetries - 3;
                    _infoTimedOut = true;
                }
                else
                    RequestInfo();
            }
            if (_state == EngineState.LoadingGame && _loadRetryAt is { } retryAt && now >= retryAt && _info != null)
            {
                _loadRetryAt = null;
                _ = LoadGameAsync(_info, retry: true);
            }
            // the Connect App echoes the hello's version once it has it; it may have missed the block
            if (_state == EngineState.ConnectAppRunning && _lastPacket != null && _lastPacket.ListVersion != _helloVersion &&
                now - _helloSentAt > InfoRetry && now - _lastFrame < TimeSpan.FromMilliseconds(500))
                SendHello();
            if (_state == EngineState.Running && _plan != null && now - _planSentAt > ListRetry &&
                now - _lastPlanFrame > ListRetry && now - _lastFrame < TimeSpan.FromMilliseconds(500))
            {
                Log("The stub still uses an old watch list, sending it again");
                SendPlan();
            }
            if (_state == EngineState.Running && now - _lastLearn > TimeSpan.FromSeconds(2))
            {
                _lastLearn = now;
                LearnMisses();
            }
        }

        // rc_client needs idle calls while no frames are processed (unlock retries, pings)
        if (_rc != null && now - _lastFrame > TimeSpan.FromMilliseconds(100))
            _rc.Idle();

        if (_state == EngineState.Running && _rc != null && now - _lastRichPresence > TimeSpan.FromSeconds(1))
        {
            _lastRichPresence = now;
            _richPresence = _rc.RichPresence;
        }
        if (_state == EngineState.Running && _rc != null && now - _lastProgress > ProgressRefresh)
        {
            _lastProgress = now;
            RefreshProgress();
        }
        if (now - _lastStatus > TimeSpan.FromMilliseconds(500))
            PublishStatus();
    }

    private void TryConnect()
    {
        if (_opening)
            return;
        string? port;
        try { port = _findPort(); }
        catch (Exception ex)
        {
            Log($"port search failed: {ex.Message}");
            return;
        }
        if (port == null)
            return;
        // Opening the port runs off the engine thread: with the DS off and the USB cable in, the cart stays on the bus
        // but nothing answers its control requests, and the open hangs until the cable comes out (seen on hardware
        // 2026-12-04). On the engine thread that held up the login and everything else. One open at a time: a hung
        // open still holds the port.
        _opening = true;
        Task.Run(() => _linkFactory(port)).ContinueWith(t =>
        {
            if (_closed && t.IsCompletedSuccessfully)
                DisposeQuietly(t.Result);
            else
                Thread.Post(() => OnPortOpened(port, t));
        }, TaskScheduler.Default);
    }

    private void OnPortOpened(string port, Task<IDsLink> open)
    {
        _opening = false;
        _failedPort = open.IsCompletedSuccessfully ? null : port;
        if (!open.IsCompletedSuccessfully)
        {
            var ex = open.Exception?.GetBaseException();
            if (_state != EngineState.Error || !_message.Contains(port))
                SetState(EngineState.Error, $"Can't open {port}: {ex?.Message}");
            return;
        }
        var link = open.Result;
        if (_closed)
        {
            DisposeQuietly(link);
            return;
        }
        link.FrameReceived += f => Thread.Post(() => OnFrame(link, f));
        link.Disconnected += reason => Thread.Post(() =>
        {
            if (_link == link)
                CloseLink(reason);
        });
        _link = link;
        _lastSeq = null;
        _lastPacket = null;
        Log($"Connected to {port}");
        BeginInfo();
    }

    private static void DisposeQuietly(IDsLink link)
    {
        try { link.Dispose(); } catch { /* already gone */ }
    }

    private void CloseLink(string reason)
    {
        if (_link == null)
            return;
        Log($"Disconnected from {_link.PortName}: {reason}");
        try { _link.Dispose(); } catch { /* already gone */ }
        _link = null;
        _info = null;
        SetState(EngineState.WaitingForDs, "Waiting for the DS");
        PublishStatus();
    }

    private ushort NextVersion()
    {
        _version = (ushort)(_version + 1);
        if (_version == 0)
            _version = 1;
        return _version;
    }

    private void BeginInfo()
    {
        _infoTries = 0;
        _infoTimedOut = false;
        SetState(EngineState.ReadingInfo, "Reading the game hash from the DS");
        RequestInfo();
    }

    private void RequestInfo()
    {
        _infoTries++;
        _infoVersion = NextVersion();
        _infoSentAt = _clock.Elapsed;
        try
        {
            _link?.Send(WatchBlock.Build(_infoVersion, [WatchEntry.Absolute(RaProtocol.InfoVaddr, RaProtocol.InfoSize)]));
        }
        catch (Exception ex)
        {
            CloseLink($"write failed: {ex.Message}");
        }
    }

    private void OnFrame(IDsLink link, FramePacket f)
    {
        if (link != _link)
            return;
        var now = _clock.Elapsed;
        _lastFrame = now;
        _packets++;
        _recent.Enqueue(now);
        DropOldFrames(now);

        // a new stub session: the DS rebooted into a game without dropping the port, or another game started
        bool restarted = _lastSeq.HasValue && (f.Seq < _lastSeq.Value || f.GameCodeRaw != _lastGameCode);
        if (restarted)
            _sessionStart = now;
        else if (!_lastSeq.HasValue) // the first packet on this port: did the session just begin?
            _sessionStart = f.Seq <= FreshSeqLimit ? now : null;
        if (_lastSeq.HasValue && !restarted && f.Seq != _lastSeq.Value + 1)
            _lost += f.Seq - _lastSeq.Value - 1;
        _lastSeq = f.Seq;
        _lastGameCode = f.GameCodeRaw;
        _lastPacket = f;
        if (restarted)
        {
            Log($"The stub restarted (game {f.GameCode}, packet {f.Seq})");
            BeginInfo();
            return;
        }

        switch (_state)
        {
            case EngineState.ReadingInfo when f.ListVersion == _infoVersion:
                var info = InfoBlock.Decode(f.Payload);
                if (info == null)
                {
                    SetState(EngineState.Error, "This loader has no info block. Deploy the RASTOCK picoLoader7.bin and picoLoader9.bin.");
                    return;
                }
                _ = OnInfo(info);
                break;
            case EngineState.Running when f.ListVersion == _planVersion && _plan != null:
                _lastPlanFrame = now;
                _plan.Apply(f.Payload, _shadow);
                _shadow.Tracking = true;
                _rc!.DoFrame();
                _framesEvaluated++;
                break;
            // only after the info timeout: the stub answers again. Every other error stays until a new game start or
            // a reconnect (the stub keeps echoing the info request's version, so this would rerun the info step every frame)
            case EngineState.Error when _infoTimedOut && f.ListVersion == _infoVersion:
                BeginInfo();
                break;
        }
    }

    private void SendHello()
    {
        if (_link == null)
            return;
        _helloVersion = NextVersion();
        _helloSentAt = _clock.Elapsed;
        var user = _rc?.User;
        try
        {
            _link.Send(HelloBlock.Build(_helloVersion, user?.DisplayName));
        }
        catch (Exception ex)
        {
            CloseLink($"write failed: {ex.Message}");
        }
    }

    private async Task OnInfo(InfoBlock info)
    {
        if (info.IsConnectApp)
        {
            // dspicora.nds: not a game. It returns to Pico Launcher after the hello, keeping the USB device up;
            // the next game's stub takes it over and shows up here as a stub restart.
            Log($"DS: Connect App, protocol {info.Protocol}, build {info.StubVersionText ?? "unknown"}");
            SendHello();
            SetState(EngineState.ConnectAppRunning, _rc?.User == null
                ? "The DS is ready. Log in, then start a game in Pico Launcher"
                : "The DS is ready. Start a game in Pico Launcher");
            return;
        }
        _info = info;
        Log($"DS: game {info.GameCode}, stub protocol {info.Protocol}, build {info.StubVersionText ?? "unknown"}, " +
            $"features 0x{info.Features:X}, hash {info.Hash ?? "none"}");
        // the DS-side build is the User-Agent's "core" part, for this game's requests on
        string userAgent = _rc!.UserAgent;
        _rc.SetStubVersion(info.StubVersionText);
        if (_rc.UserAgent != userAgent)
            Log($"User-Agent: {_rc.UserAgent}");
        if (info.CheatsLeftOut)
            Log("Cheats were switched on for this game in Pico Launcher; the loader left them out for achievements");
        if (!info.HasHash)
        {
            SetState(EngineState.Error, "The loader didn't compute a game hash. Deploy the RASTOCK picoLoader7.bin together with picoLoader9.bin.");
            return;
        }
        if (!info.SupportsChains)
            Log("This stub has no pointer chains; sets with AddAddress won't work");
        if (_loadedHash == info.Hash && _plan != null)
        {
            Log("Same game as before: the console restarted, resetting achievement progress");
            // a hardcore game that was already running when the port reopened stays hardcore; Casual turns hardcore
            // only when the restart was seen (enabling it pauses rc_client until the Reset below)
            ApplyMode(_rc!.Hardcore);
            _rc.Reset();
            if (SendPlan())
                SetState(EngineState.Running, "Running");
            return;
        }
        if (_rc?.User == null)
        {
            SetState(EngineState.WaitingForLogin, "Log in to RetroAchievements to start");
            return;
        }
        await LoadGameAsync(info);
    }

    /// <param name="retry">A planned retry after a failed load (Tick); otherwise a new load with all its retries.</param>
    private async Task LoadGameAsync(InfoBlock info, bool retry = false)
    {
        if (_rc == null || info.Hash == null)
            return;
        _loadRetryAt = null;
        if (!retry)
            _loadFailures = 0;
        if (_loadedHash != null)
        {
            _rc.UnloadGame();
            _loadedHash = null;
            _plan = null;
            AchievementsChanged?.Invoke([]);
            LeaderboardsChanged?.Invoke([]);
        }
        SetState(EngineState.LoadingGame, $"Loading the achievement set for {info.GameCode}");
        ApplyMode(false);
        var r = await _rc.LoadGameAsync(info.Hash);
        if (_info != info)
            return; // the DS changed while loading
        if (!r.Ok)
        {
            // RC_NO_GAME_LOADED = -29: the hash isn't known to RetroAchievements
            if (r.Code == -29)
                SetState(EngineState.NoGame, $"RetroAchievements doesn't know this ROM (hash {info.Hash})");
            else if (++_loadFailures <= LoadRetries)
            {
                // stays LoadingGame; Tick starts the next try
                Log($"Loading the game failed: {r.Error}. Trying again in {LoadRetryDelay.TotalSeconds:0} s ({_loadFailures}/{LoadRetries})");
                _loadRetryAt = _clock.Elapsed + LoadRetryDelay;
            }
            else
                SetState(EngineState.Error, $"Loading the game failed: {r.Error}");
            return;
        }
        var game = _rc.Game;
        _loadedHash = info.Hash;
        Log($"Game: {game?.Title} (id {game?.Id}), {game?.NumAchievements} achievements, {game?.NumUnlocked} unlocked");
        Log(_rc.Hardcore ? "Mode: Hardcore"
            : _settings.Hardcore ? "Mode: Casual for now. The game was already running, so Hardcore starts when it is restarted on the DS"
            : "Mode: Casual");
        _learned.Clear();
        BuildPlan();
        var achievements = _rc.GetAchievements();
        RememberProgress(achievements);
        AchievementsChanged?.Invoke(achievements);
        var leaderboards = _rc.GetLeaderboards();
        if (leaderboards.Count > 0)
            Log($"Leaderboards: {leaderboards.Count}, {leaderboards.Count(l => l.IsUnsupported)} not supported on the DS");
        LeaderboardsChanged?.Invoke(leaderboards);
        if (!SendPlan())
            return;
        SetState(EngineState.Running, "Running");
        if (game != null && achievements.FirstOrDefault(a => a.Rarity > 0) is { } any)
            _ = FetchPlayersTotalAsync(info.Hash, game.Id, any.Id);
    }

    /// <summary>
    /// Sets rc_client's mode for a game that is about to load or restart: the user's choice, but hardcore only when the
    /// companion saw this game session begin, shortly before (<paramref name="keepHardcore"/>: a running hardcore game
    /// may stay hardcore).
    /// </summary>
    private void ApplyMode(bool keepHardcore)
    {
        bool fresh = _sessionStart is { } start && _clock.Elapsed - start <= HardcoreStartWindow;
        _rc!.SetHardcore(_settings.Hardcore && (fresh || keepHardcore));
    }

    /// <summary>The loaded game's lists again, after something changed every row (the mode).</summary>
    private void PublishLists()
    {
        if (_rc == null || _loadedHash == null)
            return;
        var list = _rc.GetAchievements();
        RememberProgress(list);
        AchievementsChanged?.Invoke(list);
        LeaderboardsChanged?.Invoke(_rc.GetLeaderboards());
    }

    /// <summary>One r=achievementwondata request for the game's player count; the list shows unlock counts with it.</summary>
    private async Task FetchPlayersTotalAsync(string hash, uint gameId, uint achievementId)
    {
        var user = _rc?.User;
        if (user == null || string.IsNullOrEmpty(user.Token))
            return;
        uint? players = await UnlockCounts.FetchPlayersTotalAsync(_api, _settings.Host, user.Username, user.Token,
            achievementId);
        Thread.Post(() =>
        {
            if (_loadedHash != hash)
                return; // another game by now
            if (players is uint p)
            {
                Log($"Game players on RetroAchievements: {p}");
                PlayersTotalChanged?.Invoke(gameId, p);
            }
            else
                Log("Couldn't get the game's player count; the list shows unlock rates only");
        });
    }

    /// <summary>Publishes the list again when a locked achievement's Measured progress moved since the last time.</summary>
    private void RefreshProgress()
    {
        var list = _rc!.GetAchievements();
        bool changed = false;
        foreach (var a in list)
        {
            if (a.IsUnlocked)
                continue;
            if (!_shownProgress.TryGetValue(a.Id, out var shown) || shown != a.MeasuredProgress)
            {
                changed = true;
                break;
            }
        }
        if (!changed)
            return;
        RememberProgress(list);
        AchievementProgressChanged?.Invoke(list);
    }

    private void RememberProgress(IReadOnlyList<RcAchievement> list)
    {
        _shownProgress.Clear();
        foreach (var a in list)
            if (!a.IsUnlocked)
                _shownProgress[a.Id] = a.MeasuredProgress;
    }

    private void BuildPlan()
    {
        var memrefs = _rc!.GetMemRefs();
        _plan = WatchPlanner.Build(memrefs, new WatchPlannerOptions
        {
            ExtraReads = _learned,
            FastPayloadMax = _info?.FastPayloadMax ?? RaProtocol.FastPayloadMax,
        });
        Log($"Watch list: {memrefs.Count} memrefs -> {_plan.Entries.Count} entries, {_plan.PayloadBytes} payload bytes " +
            $"({_plan.AbsoluteReads} plain reads, {_plan.ChainRoots} pointer roots, {_plan.ChainLeaves} chain reads, {_plan.WastedBytes} bytes padding)");
        foreach (var n in _plan.Notes)
            Log("  note: " + n);
        foreach (var u in _plan.Unsupported.Take(20))
            Log("  unsupported: " + u);
        if (_plan.Unsupported.Count > 20)
            Log($"  ... and {_plan.Unsupported.Count - 20} more unsupported");
    }

    /// <summary>Sends the plan to the stub. False when it went nowhere: no link, a plan the watch block can't hold (an
    /// error, the port stays open), or a write failure (the link closes).</summary>
    private bool SendPlan()
    {
        if (_plan == null || _link == null)
            return false;
        if (!_plan.FitsWatchBlock)
        {
            // not a port problem: closing and reopening the port would send the same plan again, once a second
            SetState(EngineState.Error, $"{SetTooBigPrefix}{_plan.Entries.Count} memory reads, but the DS can send " +
                $"only {RaProtocol.WatchMaxEntries}. Its achievements can't run on the DS yet.");
            return false;
        }
        _planVersion = NextVersion();
        _planSentAt = _clock.Elapsed;
        _shadow.ResetKnown();
        try
        {
            _link.Send(WatchBlock.Build(_planVersion, _plan.Entries));
            return true;
        }
        catch (Exception ex)
        {
            CloseLink($"write failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// rcheevos read bytes the plan never delivered: an address the planner didn't model (pointer arithmetic it
    /// can't follow). Add them as plain reads. Reads at a chain leaf's bare offset are a null pointer plus offset and
    /// aren't learned.
    /// </summary>
    private void LearnMisses()
    {
        if (_shadow.MissedReads.Count == 0 || _plan == null)
            return;
        var leafOffsets = _plan.Entries.Where(e => e.Relative).Select(e => e.Address).ToHashSet();
        var fresh = _shadow.MissedReads
            .Where(m => !_learned.Contains(m) && !leafOffsets.Contains(m.Address))
            .Take(MaxLearnedReads - _learned.Count)
            .ToList();
        _shadow.MissedReads.Clear();
        if (fresh.Count == 0)
            return;
        foreach (var m in fresh)
        {
            _learned.Add(m);
            Log($"Learned read 0x{m.Address:X7}:{m.Bytes} (not in the planned list)");
        }
        BuildPlan();
        SendPlan();
    }

    // ---------------- rcheevos events

    private void OnRcEvent(RcEvent e)
    {
        switch (e.Type)
        {
            case RcEventType.AchievementTriggered when e.IsWarning:
                // e.g. "Warning: Unknown Emulator": the server won't take hardcore unlocks from this client
                Log($"Notice from RetroAchievements: {e.Title} - {e.Description}");
                break;
            case RcEventType.AchievementTriggered:
                Log($"UNLOCKED: {e.Title} ({e.Points} points) - {e.Description}");
                Thread.Post(() =>
                {
                    var list = _rc?.GetAchievements() ?? [];
                    RememberProgress(list);
                    AchievementsChanged?.Invoke(list);
                });
                break;
            // the window takes this progress from the event itself, so what RefreshProgress last published is stale:
            // forget it and the next refresh publishes the current value, also a drop within the second (4/10, then 0)
            // that would otherwise look like no change and leave 4/10 on screen
            case RcEventType.ProgressIndicatorShow or RcEventType.ProgressIndicatorUpdate when e.Id != 0:
                _shownProgress.Remove(e.Id);
                break;
            case RcEventType.GameCompleted:
                Log("All achievements of this game unlocked!");
                break;
            case RcEventType.ServerError:
                Log($"Server error ({e.Title}): {e.Text}");
                break;
            case RcEventType.Disconnected:
                Log("Can't reach RetroAchievements; unlocks are kept and sent later");
                break;
            case RcEventType.Reconnected:
                Log("RetroAchievements reachable again, pending unlocks sent");
                break;
            case RcEventType.LeaderboardStarted:
            case RcEventType.LeaderboardFailed:
            case RcEventType.LeaderboardSubmitted:
                Log($"Leaderboard {e.Type}: {e.Title} {e.Text}");
                break;
            case RcEventType.LeaderboardScoreboard when e.Scoreboard is { } s:
                Log($"Leaderboard {e.Title}: submitted {s.SubmittedScore}, best {s.BestScore}, rank {s.NewRank} of {s.NumEntries}");
                break;
        }
        Notification?.Invoke(e);
    }

    // ---------------- status

    private void SetState(EngineState state, string message)
    {
        bool changed = state != _state || message != _message;
        _state = state;
        _message = message;
        if (changed)
        {
            Log($"[{state}] {message}");
            PublishStatus();
        }
    }

    /// <summary>Forgets the frames older than the frames/s window, also while none arrive: frames/s falls to 0 when the DS
    /// goes quiet instead of keeping its last value.</summary>
    private void DropOldFrames(TimeSpan now)
    {
        while (_recent.Count > 0 && now - _recent.Peek() > LinkLostAfter)
            _recent.Dequeue();
    }

    private EngineStatus BuildStatus()
    {
        var p = _lastPacket;
        var now = _clock.Elapsed;
        DropOldFrames(now);
        bool linkLost = _state == EngineState.Running && _link != null && now - _lastFrame > LinkLostAfter;
        var stats = new LinkStats(_packets, _lost, _recent.Count / LinkLostAfter.TotalSeconds, _framesEvaluated,
            p?.SkipOwner ?? 0, p?.SkipLock ?? 0, p?.SkipHost ?? 0,
            (_link as DsLink)?.Resyncs ?? 0, p?.ListVersion ?? 0, _shadow.Misses, _rc?.UnreadableReads ?? 0);
        bool gameUp = _loadedHash != null || _state == EngineState.LoadingGame;
        return new EngineStatus(_state, _message, _link?.PortName ?? _failedPort, _info, _rc?.User, _rc?.Game, _plan,
            _state == EngineState.Running ? _richPresence : null, stats, _settings.Hardcore,
            _settings.Hardcore && gameUp && _rc?.Hardcore != true,
            linkLost, linkLost ? DateTime.Now - (now - _lastFrame) : null);
    }

    private void PublishStatus()
    {
        _lastStatus = _clock.Elapsed;
        StatusChanged?.Invoke(BuildStatus());
    }

    private void Log(string line) => LogLine?.Invoke($"{DateTime.Now:HH:mm:ss.fff} {line}");

    /// <summary>For the CLI's analysis mode: loads a game by hash (after login) and returns the plan.</summary>
    public Task<(RcResult Result, RcGame? Game, IReadOnlyList<MemRef> MemRefs, WatchPlan? Plan)> AnalyzeAsync(string hash) =>
        Thread.Invoke(async () =>
        {
            while (_loginBusy)
                await Task.Delay(50);
            if (_rc == null)
                return (new RcResult(-1, "engine not started"), (RcGame?)null, (IReadOnlyList<MemRef>)[], (WatchPlan?)null);
            if (_rc.User == null)
                return (new RcResult(-1, "not logged in"), null, [], null);
            var r = await _rc.LoadGameAsync(hash);
            if (!r.Ok)
                return (r, null, [], null);
            var memrefs = _rc.GetMemRefs();
            return (r, _rc.Game, (IReadOnlyList<MemRef>)memrefs, WatchPlanner.Build(memrefs));
        });
}
