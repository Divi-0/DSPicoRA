using System.Diagnostics;
using System.IO.Abstractions;
using DSPicoRA.Companion.Features.Achievements;
using DSPicoRA.Companion.Features.Connection;
using DSPicoRA.Companion.Features.PointerMisses;
using DSPicoRA.Companion.Features.Settings;
using DSPicoRA.Companion.Features.WatchPlanning;
using DSPicoRA.Companion.Shared.Http;
using DSPicoRA.Companion.Shared.Protocol;
using DSPicoRA.Companion.Shared.Rcheevos;
using DSPicoRA.Companion.Shared.Secrets;
using Microsoft.Extensions.Logging;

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

/// <summary>The OS credential store behind "Keep me logged in", for the window: its name ("Windows Credential Manager"),
/// and why it can't be used here, if it can't.</summary>
public sealed record SavedLoginStore(string Name, string? UnavailableReason)
{
    public bool Available => UnavailableReason == null;
}

/// <param name="Hardcore">The mode the user chose (the switch).</param>
/// <param name="HardcorePending">Hardcore is chosen but the current game runs in Casual: it was switched on mid-game, or the
/// game was already running when the companion first saw it. Hardcore starts when the game is restarted on the DS.</param>
/// <param name="LinkLost">A game is running but no frame has arrived for <see cref="CompanionEngine.LinkLostAfter"/>.</param>
/// <param name="LastFrameAt">When the last frame arrived (local time), while <paramref name="LinkLost"/>.</param>
/// <param name="LoggingIn">A login is on its way to RetroAchievements: one with the password, or the saved one.</param>
/// <param name="SavedLogin">The login on its way is the saved one ("Keep me logged in"), at the start: the window says
/// "Logging in as …" instead of showing the form.</param>
/// <param name="LoginNotice">What the user should know about the saved login (it expired, it couldn't be saved, the
/// server can't be reached), or null.</param>
/// <param name="LoginStore">The OS credential store "Keep me logged in" uses; null until the engine has asked it.</param>
/// <param name="KeepLoggedIn">"Keep me logged in" as the engine saved it: a login saves what the form sent, which is
/// off where the store can't be used.</param>
public sealed record EngineStatus(
    EngineState State, string Message, string? Port, InfoBlock? Info, RcUser? User, RcGame? Game,
    WatchPlan? Plan, string? RichPresence, LinkStats Stats, bool Hardcore = CompanionSettings.DefaultHardcore, bool HardcorePending = false,
    bool LinkLost = false, DateTime? LastFrameAt = null, bool LoggingIn = false, bool SavedLogin = false,
    string? LoginNotice = null, SavedLoginStore? LoginStore = null, bool KeepLoggedIn = false)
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
    /// back in Pico Launcher, while the cart, powered over USB, keeps the port open. Also the window packets/s counts over.</summary>
    public static readonly TimeSpan LinkLostAfter = TimeSpan.FromSeconds(2);
    private const int InfoRetries = 10;
    /// <summary>A set that fails to load is tried this many more times, <see cref="LoadRetryDelay"/> apart, before the
    /// error shows. Then the engine waits for a new game start, a reconnect or a new login: no request loop on dorequest.php.</summary>
    private const int LoadRetries = 3;
    private static readonly TimeSpan LoadRetryDelay = TimeSpan.FromSeconds(1);
    private const int MaxLearnedReads = 16;
    /// <summary>The bytes behind null pointers (<see cref="WatchPlanner.NullTargets"/>) took longer than this: the game
    /// goes on without them.</summary>
    private static readonly TimeSpan NullTargetsTimeout = TimeSpan.FromSeconds(5);
    /// <summary>The start of the error for a watch list the DS can't take (more entries than one watch block holds).</summary>
    public const string SetTooBigPrefix = "This achievement set needs ";
    /// <summary>The saved login at the start that got no answer (offline, server down) is tried this many more times,
    /// <see cref="SavedLoginRetryDelay"/> apart, while the login form stays usable.</summary>
    private const int SavedLoginRetries = 3;
    private static readonly TimeSpan SavedLoginRetryDelay = TimeSpan.FromSeconds(5);
    public const string SavedLoginExpired = "Your saved login has expired. Enter your password to log in again.";
    public const string SavedLoginRetrying = "Can't reach RetroAchievements right now. Trying your saved login again…";
    public const string SavedLoginOffline =
        "Can't reach RetroAchievements. Log in with your password, or restart DSPicoRA to try your saved login again.";

    private readonly CompanionSettings _settings;
    private readonly Func<string, IDsLink> _linkFactory;
    // a port open in progress on the thread pool (TryConnect); set once the engine shuts down (a late open is closed)
    private bool _opening;
    private volatile bool _closed;
    // the port the last open failed on, for the status while there is no link ("There's no COM3 on this PC")
    private string? _failedPort;
    // the detected port that was gone by its open and already said so in the log: the engine retries once a second, and
    // Windows can keep listing an unplugged port for as long as the cable is out
    private string? _gonePortLogged;
    private readonly Func<string?> _findPort;
    private readonly IRaApiClient _api;
    private readonly RaUserAgent _userAgent;
    private readonly IFileSystem _fileSystem;
    private readonly ISecretStore _secrets;
    private readonly ILogger<CompanionEngine> _logger;
    private readonly ILogger<RcClient> _rcLogger;
    // the credential store as the window sees it (null until asked, at the start)
    private SavedLoginStore? _loginStore;
    // the saved login at the start is on its way; what the window should say about it; its retries after no answer
    private bool _savedLoginRunning;
    private string? _loginNotice;
    private int _savedLoginFailures;
    private TimeSpan? _savedLoginRetryAt;
    // the saved login's current try (the start's or a retry), which a password login waits for: rc_client takes one
    // login at a time
    private Task _savedLogin = Task.CompletedTask;
    // the user logs in with the password (or logged out): the saved login neither retries nor says anything any more
    private bool _savedLoginSuperseded;
    // a password login is on its way, from the click until its login is stored
    private bool _passwordLogin;
    // the credential store's calls run one at a time, in the order they were made: switching "Keep me logged in" on and
    // off quickly ends with what the box shows
    private readonly SemaphoreSlim _storeLock = new(1, 1);
    private readonly TaskCompletionSource<RcResult?> _savedLoginDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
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
    // when misses were last logged (null: never, so the first ones are logged even in the engine's first 10 s)
    private TimeSpan? _lastMissReport;
    // a long plan arriving on the DS: blocks it has, and when that last changed
    private int _planBlocksLoaded;
    private TimeSpan _planProgressAt;
    // groups of the plan that reached the PC at least once since it was sent
    private bool[] _groupsSeen = [];
    private int _groupsMissing;
    // a plan evaluated by group (WatchPlan.EvaluatesByGroup, and rcheevos took its groups): the VBlank of each group's
    // last evaluated sample
    private bool _evaluateByGroup;
    private uint?[] _groupEvaluatedAt = [];
    // whether each group's last sample read bytes never delivered (RcClient.DoGroupFrame): only a clean one lets the next drop
    private bool[] _groupMissed = [];
    // a game start's first sample of each group only primes rcheevos (RcClient.PrimeGroup): set at NewGameStart, cleared
    // once every group (without groups: group 0) was primed; which groups of the current plan were
    private bool _primePending;
    private bool[] _groupPrimed = [];
    // delta packets: each group's last payload; when the DS was last asked for full packets
    private readonly DeltaDecoder _deltas = new();
    // the backlog (RAF4 records of group 0 from VBlanks the DS couldn't send then): the last record's payload, a chain of
    // its own beside group 0's packets; the drop counter of the last RAF4 packet
    private readonly DeltaDecoder _backlog = new();
    private int? _backlogDropped;
    private TimeSpan? _keyframeAskedAt;
    private long _keyframesAsked;
    /// <summary>The DS is asked for full packets at most this often (a delta it can't decode is skipped meanwhile).</summary>
    private static readonly TimeSpan KeyframeRetry = TimeSpan.FromMilliseconds(250);
    private int _infoTries;
    // the Error came from the info timeout: the stub's next answer to the info request starts over (OnFrame)
    private bool _infoTimedOut;
    /// <summary>Fewer memrefs may be in use than the plan reads (<see cref="Replan"/>).</summary>
    private bool _replanPending;
    // failed loads of the current set so far, and when the next try is due (null: none planned)
    private int _loadFailures;
    private TimeSpan? _loadRetryAt;
    private uint? _lastSeq;
    private uint _lastGameCode;
    private long _packets, _lost, _framesEvaluated;
    private readonly Queue<TimeSpan> _recent = new();
    private FramePacket? _lastPacket;
    // The last packet of the port before this one (the port went away and came back), and whether the first packet on
    // this port carries on from it: the same game, later packet and VBlank numbers. Then the stub kept running (the cable,
    // or the stub dropping off the bus for a frame packet the host never took), and the game's progress stays.
    private FramePacket? _packetBeforeReopen;
    private bool _sameSession;
    private string? _richPresence;
    private readonly HashSet<(uint Address, int Bytes)> _learned = [];
    // the reads that missed in the last learning round (LearnMisses learns only what misses again)
    private HashSet<(uint Address, int Bytes)> _missedBefore = [];
    // when the current game start's set was loaded (or the game restarted), and whether its lasting misses were
    // reported already (LastingMisses: once per game start)
    private TimeSpan _gameStartedAt;
    private bool _lastingMissesReported;
    // the list that reads the bytes behind null pointers once per game, while it runs (before the plan is sent): its
    // version, when it went out, and its groups that came at least once
    private WatchPlan? _nullTargets;
    private ushort _nullTargetsVersion;
    private TimeSpan _nullTargetsSentAt;
    private bool[] _nullGroupsSeen = [];
    private int _nullGroupsMissing;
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
    /// <summary>The loaded game's achievement sets, the core set first (empty when no game is loaded). Raised before the
    /// lists of the same game, so their rows find their set.</summary>
    public event Action<IReadOnlyList<RcSubset>>? SubsetsChanged;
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
    /// <summary>A loaded achievement set's player count from RA (set id, players), for the list's unlock counts. Each
    /// set is a game of its own on RA, so each has its own count.</summary>
    public event Action<uint, uint>? PlayersTotalChanged;
    /// <summary>rcheevos kept reading memory the DS didn't send (the same reads in two learning rounds in a row): some
    /// achievements may not unlock. Raised once per game start (engine thread).</summary>
    public event Action<PointerMissReport>? LastingMisses;

    /// <param name="api">The RetroAchievements API (the typed client from <see cref="CompanionServices"/>).</param>
    /// <param name="userAgent">The app's User-Agent: the stub's version goes into it.</param>
    /// <param name="fileSystem">The app's file system (Debug builds save set data through it).</param>
    /// <param name="secrets">The OS credential store, for "Keep me logged in".</param>
    /// <param name="logger">The engine's log.</param>
    /// <param name="rcLogger">The log of the rcheevos client the engine makes (rcheevos' own messages, HTTP errors).</param>
    /// <param name="linkFactory">Opens a port by name; default: the serial port.</param>
    /// <param name="findPort">Returns the port to use now, or null; default: the settings' port or auto-detect.</param>
    public CompanionEngine(CompanionSettings settings, IRaApiClient api, RaUserAgent userAgent, IFileSystem fileSystem,
        ISecretStore secrets, ILogger<CompanionEngine> logger, ILogger<RcClient> rcLogger,
        Func<string, IDsLink>? linkFactory = null, Func<string?>? findPort = null)
    {
        _settings = settings;
        _api = api;
        _userAgent = userAgent;
        _fileSystem = fileSystem;
        _secrets = secrets;
        _logger = logger;
        _rcLogger = rcLogger;
        _linkFactory = linkFactory ?? (name => new DsLink(name));
        _findPort = findPort ?? (() => _settings.PortName ?? DsPorts.FindDsPico());
        _version = (ushort)((DateTimeOffset.UtcNow.ToUnixTimeSeconds() & 0x3FFF) | 0x4000); // never reused across runs
        Thread = new EngineThread("DSPicoRA engine");
        Thread.UnhandledException += ex => _logger.LogError(ex, "Engine error");
    }

    public string UserAgent => _userAgent.Current;

    public void Start() => Thread.Post(() =>
    {
        _rc = new RcClient(Thread.Post, _api, _userAgent, _shadow, _fileSystem, _rcLogger);
        _rc.EventRaised += OnRcEvent;
        _rc.AwardAnswered += (id, ok, error) =>
        {
            if (ok)
                _logger.LogInformation("Unlock {Id} accepted by RetroAchievements", id);
            else
                _logger.LogError("Unlock {Id} not accepted: {Error}", id, error);
            AwardAnswered?.Invoke(id, ok, error);
        };
        if (!string.IsNullOrEmpty(_settings.Host))
            _rc.SetHost(_settings.Host);
        _logger.LogInformation("{UserAgent}", _rc.UserAgent);
        _timer = new Timer(_ => Thread.Post(Tick), null, 100, 100);
        // with "Keep me logged in" and a login in the OS credential store, the start logs in with it; otherwise each
        // start begins logged out (the token is never in a file, CompanionSettings)
        _ = StartLoginAsync();
        PublishStatus();
    });

    /// <summary>The saved login at the start: the result of its first try, or null when there was none to try (no
    /// "Keep me logged in", nothing stored, no credential store). A host without the login form asks for the password after that.</summary>
    public Task<RcResult?> SavedLoginDone => _savedLoginDone.Task;

    public void Dispose()
    {
        _closed = true;
        _savedLoginDone.TrySetResult(null);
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

    /// <summary>Logs in with the password. On success <paramref name="keepLoggedIn"/> is saved as the user's choice: on,
    /// the token goes into the OS credential store; off, a stored one for this user goes. A login as another user than
    /// the last one removes the last one's stored login. A saved login still on its way (a retry after no answer) is
    /// waited for, not raced: if it gets in as this user meanwhile, that login counts.</summary>
    public Task<RcResult> LoginAsync(string username, string password, bool keepLoggedIn) => Thread.Invoke(async () =>
    {
        if (_rc == null)
            return new RcResult(-1, "engine not started");
        if (_passwordLogin)
            return new RcResult(-1, "A login is already on its way. Wait a moment, then try again.");
        _passwordLogin = true;
        // the user logs in themselves: no more tries with the saved login
        _savedLoginSuperseded = true;
        _savedLoginRetryAt = null;
        _loginNotice = null;
        PublishStatus();
        try
        {
            if (!_savedLogin.IsCompleted)
            {
                _logger.LogInformation("Waiting for the saved login on its way, then logging in with the password");
                await _savedLogin;
            }
            if (_rc == null)
                return new RcResult(-1, "engine not started");
            string? lastUser = _settings.Username;
            RcResult r;
            // the saved login got in as this user while the password was on its way: it already did AfterLogin
            bool alreadyIn = _rc.User is { } current &&
                             string.Equals(current.Username, username.Trim(), StringComparison.OrdinalIgnoreCase);
            if (alreadyIn)
                r = new RcResult(0, null);
            else
            {
                if (_rc.User != null)
                    DropLogin(); // the saved login got in as someone else
                _loginBusy = true;
                PublishStatus();
                try
                {
                    r = await _rc.LoginWithPasswordAsync(username, password);
                }
                finally
                {
                    _loginBusy = false;
                }
            }
            if (!r.Ok)
            {
                await AfterLogin(r);
                return r;
            }
            _settings.KeepLoggedIn = keepLoggedIn;
            // the credential store's write runs alongside the game load: a locked keyring's unlock prompt must not
            // hold up the game or the Connect App's hello
            var keep = SyncSavedLoginAsync(lastUser);
            if (!alreadyIn)
                await AfterLogin(r);
            await keep;
            return r;
        }
        finally
        {
            _passwordLogin = false;
            PublishStatus();
        }
    });

    /// <summary>
    /// "Keep me logged in" switched in Settings. Saved as the user's choice; while logged in, on stores the token the
    /// engine already has (no new login) and off removes the stored one at once. False when that failed. Switched
    /// quickly on and off, the store ends with the last choice.
    /// </summary>
    public Task<bool> SetKeepLoggedInAsync(bool keepLoggedIn) => Thread.Invoke(async () =>
    {
        _settings.KeepLoggedIn = keepLoggedIn;
        _settings.Save();
        bool ok = _rc?.User == null || await SyncSavedLoginAsync(null);
        PublishStatus();
        return ok;
    });

    public Task LogoutAsync() => Thread.Invoke(async () =>
    {
        string? user = _rc?.User?.Username;
        // first of all: the next start doesn't log in by itself, even if removing the stored login fails below
        _settings.LoginSaved = false;
        _settings.Save();
        _savedLoginSuperseded = true;
        DropLogin();
        // and the stored one: the next start asks for the password ("Keep me logged in" stays as the user left it)
        if (user != null && LoginKey(user) is var key && !await StoreAsync(s => s.Delete(key), false))
        {
            _logger.LogWarning("Couldn't remove the saved login from {Store}", _secrets.StoreName);
            _loginNotice = LoginNotRemoved(_secrets.StoreName);
            PublishStatus();
        }
        return true;
    });

    /// <summary>The notice after a logout or "Keep me logged in" off that couldn't remove the stored login.</summary>
    public static string LoginNotRemoved(string storeName) =>
        $"Couldn't remove your saved login from {storeName}. DSPicoRA won't use it, and you can delete it there.";

    /// <summary>Logs rc_client out and clears what came with the login: the game, the lists, the Connect App's user.</summary>
    private void DropLogin()
    {
        _rc?.Logout(); // drops the in-memory token
        _savedLoginRetryAt = null;
        _loginNotice = null;
        _loadedHash = null;
        _plan = null;
        if (_state == EngineState.ConnectAppRunning)
            SendHello(); // the Connect App shows who is logged in
        else if (_link != null)
            SetState(EngineState.WaitingForLogin, "Logged out");
        PublishStatus();
        SubsetsChanged?.Invoke([]);
        AchievementsChanged?.Invoke([]);
        LeaderboardsChanged?.Invoke([]);
    }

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
            _logger.LogInformation(gameUp && wasHardcore ? "Mode: Casual for the rest of this game" : "Mode: Casual");
            if (gameUp && wasHardcore)
            {
                PublishLists(); // unlocked states and leaderboards follow the mode
                _replanPending = true; // and with them what rcheevos reads
            }
        }
        else
            _logger.LogInformation(gameUp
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

    /// <summary>The stored login of <paramref name="username"/> on the settings' host.</summary>
    private SecretKey LoginKey(string username) => new(_settings.Host, username);

    /// <summary>
    /// At the start: asks the credential store whether it works here (for the "Keep me logged in" box), then logs in with
    /// the saved login if the user chose to keep it. The store's calls run on the thread pool: they can block (an unlock
    /// prompt from the desktop, a slow session bus).
    /// </summary>
    private async Task StartLoginAsync()
    {
        // from the first status on: the window says "Logging in as …" instead of flashing the empty form
        _savedLoginRunning = HasSavedLogin(_settings);
        try
        {
            _loginStore = await StoreAsync(s => new SavedLoginStore(s.StoreName, s.UnavailableReason),
                new SavedLoginStore(NoSecretStore.Name, "The credential store didn't start"));
            if (_loginStore.UnavailableReason is { } reason)
                _logger.LogInformation("Keep me logged in isn't available here: {Reason}", reason);
            if (_savedLoginRunning)
            {
                _savedLogin = SavedLoginAsync(retry: false);
                await _savedLogin;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError("Logging in with the saved login failed: {Error}", ex.Message);
        }
        finally
        {
            // whatever happened: the form shows, and whoever waits on SavedLoginDone stops waiting
            _loginStore ??= new SavedLoginStore(NoSecretStore.Name, "The credential store didn't start");
            _savedLoginRunning = false;
            _savedLoginDone.TrySetResult(null);
            PublishStatus();
        }
    }

    /// <summary>The start logs in by itself: "Keep me logged in" is on and a login for the username went into the
    /// credential store (and wasn't removed or logged out since). The window uses it for its first look too.</summary>
    public static bool HasSavedLogin(CompanionSettings settings) =>
        settings.KeepLoggedIn && settings.LoginSaved && !string.IsNullOrEmpty(settings.Username);

    /// <summary>
    /// Runs one credential store call on the thread pool (it can block on an unlock prompt), after the calls made before
    /// it. <paramref name="onError"/> if it throws (the stores shouldn't, but native loading can).
    /// </summary>
    private async Task<T> StoreAsync<T>(Func<ISecretStore, T> call, T onError)
    {
        await _storeLock.WaitAsync();
        try
        {
            var store = _secrets;
            return await Task.Run(() => call(store));
        }
        catch (Exception ex)
        {
            _logger.LogError("Credential store: {Error}", ex.Message);
            return onError;
        }
        finally
        {
            _storeLock.Release();
        }
    }

    /// <summary>
    /// Logs in with the token in the credential store. A token the server refuses (expired, the password changed) is
    /// removed, and the form asks for the password. No answer (offline, server down) keeps it and tries again
    /// <see cref="SavedLoginRetries"/> times; the form stays usable meanwhile.
    /// </summary>
    /// <param name="retry">A planned retry (Tick); it doesn't hide the form, which the user may be filling in.</param>
    private async Task SavedLoginAsync(bool retry)
    {
        string? user = _settings.Username;
        if (_rc == null || _rc.User != null || _loginBusy || _passwordLogin || _savedLoginSuperseded ||
            !HasSavedLogin(_settings) || string.IsNullOrEmpty(user))
        {
            _savedLoginRunning = false;
            _savedLoginDone.TrySetResult(null);
            PublishStatus();
            return;
        }
        _loginBusy = true;
        _savedLoginRunning = !retry;
        PublishStatus();
        RcResult? result = null;
        try
        {
            var key = LoginKey(user);
            string storeName = _secrets.StoreName;
            string? token = await StoreAsync(s => s.UnavailableReason == null ? s.Read(key) : null, null);
            if (token == null || _rc == null)
            {
                if (!retry)
                {
                    _logger.LogInformation("No saved login in {Store}; log in with the password", storeName);
                    _settings.LoginSaved = false;
                    _settings.Save();
                }
                return;
            }
            _logger.LogInformation("Logging in with the login saved in {Store}", storeName);
            result = await _rc.LoginWithTokenAsync(user, token);
            if (result.Ok)
            {
                _loginNotice = null;
                _savedLoginFailures = 0;
                _loginBusy = false; // AfterLogin may load a game, which AnalyzeAsync waits for
                _savedLoginRunning = false;
                await AfterLogin(result);
            }
            else if (RcClient.IsRejectedLogin(result.Code))
            {
                _logger.LogWarning("RetroAchievements refused the saved login ({Error}); removed it from {Store}",
                    result.Error, storeName);
                _settings.LoginSaved = false;
                _settings.Save();
                await StoreAsync(s => s.Delete(key), false);
                if (!_savedLoginSuperseded)
                    _loginNotice = SavedLoginExpired;
            }
            else if (_savedLoginSuperseded)
                _logger.LogWarning("Logging in with the saved login failed: {Error}. The password login goes ahead", result.Error);
            else if (++_savedLoginFailures <= SavedLoginRetries)
            {
                _logger.LogWarning("Logging in with the saved login failed: {Error}. Trying again in {Seconds:0} s ({Try}/{Tries})",
                    result.Error, SavedLoginRetryDelay.TotalSeconds, _savedLoginFailures, SavedLoginRetries);
                _loginNotice = SavedLoginRetrying;
                _savedLoginRetryAt = _clock.Elapsed + SavedLoginRetryDelay;
            }
            else
            {
                _logger.LogWarning("Logging in with the saved login failed: {Error}. The login stays saved for the next start",
                    result.Error);
                _loginNotice = SavedLoginOffline;
            }
        }
        finally
        {
            _loginBusy = false;
            _savedLoginRunning = false;
            _savedLoginDone.TrySetResult(result);
            PublishStatus();
        }
    }

    /// <summary>
    /// Brings the credential store in line with "Keep me logged in" (the settings) for the logged-in user: on stores the
    /// token, off removes the stored one; a login as another user than <paramref name="lastUser"/> removes that user's.
    /// The choice is read when the call's turn at the store comes, not when it was made, so of several quick switches
    /// the last one wins. False when it failed: the login still counts, and the window says so.
    /// </summary>
    private async Task<bool> SyncSavedLoginAsync(string? lastUser)
    {
        await _storeLock.WaitAsync();
        try
        {
            var user = _rc?.User;
            string? token = _rc?.Token;
            if (user == null)
                return true; // logged out meanwhile: the logout removes the stored login
            bool keepLoggedIn = _settings.KeepLoggedIn;
            var store = _secrets;
            var key = LoginKey(user.Username);
            SecretKey? lastKey = lastUser != null && LoginKey(lastUser) != key ? LoginKey(lastUser) : null;
            bool ok;
            try
            {
                ok = await Task.Run(() =>
                {
                    if (lastKey is { } last)
                        store.Delete(last);
                    if (!keepLoggedIn)
                        return store.Delete(key);
                    return store.UnavailableReason == null && token != null && store.Write(key, token);
                });
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Credential store: {Error}", ex.Message);
                ok = false;
            }
            // only a login that is in the store now lets the next start log in by itself
            _settings.LoginSaved = keepLoggedIn && ok;
            _settings.Save();
            if (keepLoggedIn)
            {
                _loginNotice = ok ? null : $"Couldn't save the login in {store.StoreName}; you'll need your password next time.";
                if (ok)
                    _logger.LogInformation("Login saved in {Store}", store.StoreName);
                else
                    _logger.LogError("Couldn't save the login in {Store}", store.StoreName);
            }
            else
            {
                _loginNotice = ok ? null : LoginNotRemoved(store.StoreName);
                if (!ok)
                    _logger.LogError("Couldn't remove the saved login from {Store}", store.StoreName);
            }
            PublishStatus();
            return ok;
        }
        finally
        {
            _storeLock.Release();
        }
    }

    private async Task AfterLogin(RcResult r)
    {
        var user = _rc?.User;
        if (r.Ok && user != null)
        {
            // the username only: the token stays in memory, and in the OS credential store with "Keep me logged in"
            _settings.Username = user.Username;
            _settings.Save();
            _logger.LogInformation("Logged in (hardcore score {Score}, Casual score {ScoreSoftcore})", user.Score, user.ScoreSoftcore);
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
        if (_savedLoginRetryAt is { } loginRetryAt && now >= loginRetryAt)
        {
            _savedLoginRetryAt = null;
            _savedLogin = SavedLoginAsync(retry: true);
        }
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
            if (_state == EngineState.Running && _nullTargets != null && now - _nullTargetsSentAt > NullTargetsTimeout)
            {
                _logger.LogWarning("The memory behind null pointers didn't come in time ({Received} of {Packets} packets); " +
                    "going on without it", _nullTargets.GroupCount - _nullGroupsMissing, _nullTargets.GroupCount);
                SendPlan();
            }
            if (_state == EngineState.Running && _nullTargets == null && _plan != null && now - _planSentAt > ListRetry &&
                now - _lastPlanFrame > ListRetry && now - _planProgressAt > ListRetry &&
                now - _lastFrame < TimeSpan.FromMilliseconds(500))
            {
                _logger.LogInformation("The stub still uses an old watch list, sending it again");
                SendPlan();
            }
            if (_state == EngineState.Running && _replanPending && _nullTargets == null)
                Replan();
            if (_state == EngineState.Running && now - _lastLearn > TimeSpan.FromSeconds(2))
            {
                _lastLearn = now;
                if ((_lastMissReport is not { } lastReport || now - lastReport > TimeSpan.FromSeconds(10)) &&
                    _shadow.MissedReads.Count > 0)
                {
                    _lastMissReport = now;
                    ReportMisses();
                }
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
            _logger.LogError("Port search failed: {Error}", ex.Message);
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
            // A port auto-detection just found but that is gone by the open: Windows still listed it for a moment after
            // it went away (the stub dropping off the bus and coming back, a cable pulled). The engine keeps waiting for
            // the DS; a port set by hand stays an error.
            if (_settings.PortName == null && ex is FileNotFoundException)
            {
                _failedPort = null;
                if (_gonePortLogged != port)
                    _logger.LogInformation("{Port} went away before it opened; waiting for the DS", port);
                _gonePortLogged = port;
                return;
            }
            if (_state != EngineState.Error || !_message.Contains(port))
                SetState(EngineState.Error, $"Can't open {port}: {ex?.Message}");
            return;
        }
        _gonePortLogged = null;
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
        _packetBeforeReopen = _lastPacket ?? _packetBeforeReopen;
        _lastPacket = null;
        _sameSession = false;
        _logger.LogInformation("Connected to {Port}", port);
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
        _logger.LogInformation("Disconnected from {Port}: {Reason}", _link.PortName, reason);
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
            // the second info block reads as zeros on stubs without RAW2 lists
            _link?.Send(WatchBlock.Build(_infoVersion, [WatchEntry.Absolute(RaProtocol.InfoVaddr, RaProtocol.InfoSize),
                WatchEntry.Absolute(RaProtocol.Info2Vaddr, RaProtocol.Info2Size)]));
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
        {
            _sessionStart = now;
            _sameSession = false;
        }
        else if (!_lastSeq.HasValue) // the first packet on this port: did the session just begin?
        {
            _sessionStart = f.Seq <= FreshSeqLimit ? now : null;
            _sameSession = _packetBeforeReopen is { } before && f.GameCodeRaw == before.GameCodeRaw &&
                f.Seq > before.Seq && f.VBlank > before.VBlank;
        }
        if (_lastSeq.HasValue && !restarted && f.Seq != _lastSeq.Value + 1)
        {
            _lost += f.Seq - _lastSeq.Value - 1;
            // a missing packet may have been a delta's base: no group's payload can be trusted now
            _deltas.Forget();
            _backlog.Forget();
        }
        _lastSeq = f.Seq;
        _lastGameCode = f.GameCodeRaw;
        _lastPacket = f;
        if (restarted)
        {
            _logger.LogInformation("The stub restarted (game {GameCode}, packet {Seq})", f.GameCode, f.Seq);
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
            case EngineState.Running when _nullTargets != null:
                // the plan isn't sent yet: nothing to evaluate until the bytes behind null pointers came
                if (f.ListVersion == _nullTargetsVersion && f.Groups == _nullTargets.GroupCount && !f.IsDelta &&
                    !f.IsBacklog && f.Group < _nullTargets.GroupCount)
                    OnNullTargets(f);
                break;
            case EngineState.Running when f.ListVersion == 0 && f.LoadingVersion == _planVersion && _plan != null:
                // a long list still arriving on the DS
                if (f.LoadedBlocks != _planBlocksLoaded)
                {
                    _planBlocksLoaded = f.LoadedBlocks;
                    _planProgressAt = now;
                }
                break;
            case EngineState.Running when f.ListVersion == _planVersion && _plan != null && f.Groups == _plan.GroupCount:
                if (_lastPlanFrame < _planSentAt)
                    _logger.LogInformation("The DS uses the watch list after {Seconds:0.00} s", (now - _planSentAt).TotalSeconds);
                _lastPlanFrame = now;
                if (f.IsBacklog)
                {
                    OnBacklog(f, now);
                    break;
                }
                var payload = _deltas.Decode(f.Group, f.IsDelta, f.Payload, _plan.GroupPayloadLength(f.Group));
                if (payload == null)
                {
                    // a delta without the packet before it: skipped until the group comes in full
                    AskForKeyframe(now);
                    break;
                }
                ApplyAndEvaluate(f.Group, payload, f.VBlank);
                break;
            // only after the info timeout: the stub answers again. Every other error stays until a new game start or
            // a reconnect (the stub keeps echoing the info request's version, so this would rerun the info step every frame)
            case EngineState.Error when _infoTimedOut && f.ListVersion == _infoVersion:
                BeginInfo();
                break;
        }
    }

    /// <summary>Puts one group's sample into the shadow memory and evaluates the frame it was read in.</summary>
    private void ApplyAndEvaluate(int group, byte[] payload, uint vblank)
    {
        _plan!.Apply(group, payload, _shadow);
        if (!_groupsSeen[group])
        {
            _groupsSeen[group] = true;
            _groupsMissing--;
        }
        // not before every group came once: rcheevos would read bytes that never arrived
        if (_groupsMissing > 0)
            return;
        // a game start: each group's first sample becomes the one its deltas compare with, instead of the 0 rcheevos
        // starts from (a pointer read with its delta would follow 0 there: Pokémon HeartGold, 505 misses on hardware,
        // 2026-12-11). Without groups, group 0's sample primes every memref.
        if (_primePending && (_evaluateByGroup || group == 0) && !_groupPrimed[group])
        {
            _rc!.PrimeGroup(_evaluateByGroup ? group : -1);
            _groupPrimed[group] = true;
            _groupEvaluatedAt[group] = vblank;
            _primePending = _evaluateByGroup && _groupPrimed.Contains(false);
            return;
        }
        if (_evaluateByGroup)
        {
            // each group's achievements on their own sample, as many frames as went by since the last one. A sample that
            // reads bytes never delivered after a clean one is dropped (a pointer changed between two groups' samples:
            // Pokémon SoulSilver at a battle start on hardware, 2026-12-06); the next one counts its frames too. Misses
            // in the next sample as well are a read the plan lacks: from then on the samples are evaluated as they are
            var last = _groupEvaluatedAt[group];
            _shadow.Tracking = true;
            var sample = _rc!.DoGroupFrame(group, last is { } before ? vblank - before : 1,
                                           mayDrop: !_groupMissed[group]);
            _groupMissed[group] = sample != GroupSample.Clean;
            if (sample == GroupSample.Dropped)
                return;
            _groupEvaluatedAt[group] = vblank;
            if (group == 0)
                _framesEvaluated++;
            return;
        }
        // once per sample of group 0; the other groups keep their last values
        if (group != 0)
            return;
        _shadow.Tracking = true;
        _rc!.DoFrame();
        _framesEvaluated++;
    }

    /// <summary>
    /// A RAF4 packet: group 0 of VBlanks the DS couldn't send then (its ARM9 had the card slot while loading, say), oldest
    /// first. Each record is evaluated as the frame it was read in, as an emulator would have, before the packets of the
    /// VBlanks after it, which the DS sends only once its queue is out.
    /// </summary>
    private void OnBacklog(FramePacket f, TimeSpan now)
    {
        if (_backlogDropped != f.BacklogDropped)
        {
            if (f.BacklogDropped != 0)
                _logger.LogWarning("The DS's queue of frames it couldn't send was full: {Dropped} frames not kept so far",
                    f.BacklogDropped);
            _backlogDropped = f.BacklogDropped;
        }
        var records = BacklogRecord.Parse(f.Payload, f.BacklogRecords);
        if (records == null)
        {
            _logger.LogWarning("A backlog packet from the DS didn't add up (packet {Seq}): skipped", f.Seq);
            return;
        }
        int length = _plan!.GroupPayloadLength(0);
        foreach (var record in records)
        {
            var payload = _backlog.Decode(0, !record.IsFull, record.Data, length);
            if (payload == null)
            {
                // a delta without the record before it: skipped until a full record comes
                AskForKeyframe(now);
                continue;
            }
            ApplyAndEvaluate(0, payload.Length > length ? payload[..length] : payload, record.VBlank);
        }
    }

    private void AskForKeyframe(TimeSpan now)
    {
        if (_link == null || (_keyframeAskedAt is { } asked && now - asked < KeyframeRetry))
            return;
        _keyframeAskedAt = now;
        _keyframesAsked++;
        if (_keyframesAsked <= 3 || _keyframesAsked % 100 == 0)
            _logger.LogInformation("A delta packet came without its base: asked the DS for full packets ({Times} times so far)",
                _keyframesAsked);
        try
        {
            _link.Send(TuneBlock.Build(RaProtocol.TuneKeyKeyframe, 1));
        }
        catch (Exception ex)
        {
            CloseLink($"write failed: {ex.Message}");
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
            _logger.LogInformation("DS: Connect App, protocol {Protocol}, build {Build}", info.Protocol,
                info.StubVersionText ?? "unknown");
            SendHello();
            SetState(EngineState.ConnectAppRunning, _rc?.User == null
                ? "The DS is ready. Log in, then start a game in Pico Launcher"
                : "The DS is ready. Start a game in Pico Launcher");
            return;
        }
        _info = info;
        _logger.LogInformation("DS: game {GameCode}, stub protocol {Protocol}, build {Build}, features 0x{Features:X}, hash {Hash}",
            info.GameCode, info.Protocol, info.StubVersionText ?? "unknown", info.Features, info.Hash ?? "none");
        // the DS-side build is the User-Agent's "core" part, for this game's requests on
        string userAgent = _rc!.UserAgent;
        _rc.SetStubVersion(info.StubVersionText);
        if (_rc.UserAgent != userAgent)
            _logger.LogInformation("User-Agent: {UserAgent}", _rc.UserAgent);
        if (info.CheatsLeftOut)
            _logger.LogInformation("Cheats were switched on for this game in Pico Launcher; the loader left them out for achievements");
        if (!info.HasHash)
        {
            SetState(EngineState.Error, "The loader didn't compute a game hash. Deploy the RASTOCK picoLoader7.bin together with picoLoader9.bin.");
            return;
        }
        if (!info.SupportsChains)
            _logger.LogWarning("This stub has no pointer chains; sets with AddAddress won't work");
        if (_loadedHash == info.Hash && _plan != null && _sameSession)
        {
            _logger.LogInformation("Same game, still running: the port came back, achievement progress kept");
            if (SendPlan())
                SetState(EngineState.Running, "Running");
            return;
        }
        if (_loadedHash == info.Hash && _plan != null)
        {
            _logger.LogInformation("Same game as before: the console restarted, resetting achievement progress");
            // a hardcore game that was already running when the port reopened stays hardcore; Casual turns hardcore
            // only when the restart was seen (enabling it pauses rc_client until the Reset below)
            ApplyMode(_rc!.Hardcore);
            _rc.Reset();
            NewGameStart();
            BuildPlan(); // the mode may have changed, and with it which achievements are active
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
            SubsetsChanged?.Invoke([]);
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
                _logger.LogWarning("Loading the game failed: {Error}. Trying again in {Seconds:0} s ({Try}/{Tries})",
                    r.Error, LoadRetryDelay.TotalSeconds, _loadFailures, LoadRetries);
                _loadRetryAt = _clock.Elapsed + LoadRetryDelay;
            }
            else
                SetState(EngineState.Error, $"Loading the game failed: {r.Error}");
            return;
        }
        var game = _rc.Game;
        _loadedHash = info.Hash;
        _logger.LogInformation("Game: {Title} (id {Id}), {Achievements} achievements, {Unlocked} unlocked",
            game?.Title, game?.Id, game?.NumAchievements, game?.NumUnlocked);
        _logger.LogInformation(_rc.Hardcore ? "Mode: Hardcore"
            : _settings.Hardcore ? "Mode: Casual for now. The game was already running, so Hardcore starts when it is restarted on the DS"
            : "Mode: Casual");
        _learned.Clear();
        _missedBefore = [];
        _shadow.ResetFixed();
        NewGameStart();
        BuildPlan();
        var subsets = _rc.GetSubsets();
        if (subsets.Count > 1)
            _logger.LogInformation("Achievement sets: {Sets}", string.Join(", ",
                subsets.Select(s => $"{(s.IsCore ? "core" : s.Title)} ({s.NumAchievements} achievements)")));
        SubsetsChanged?.Invoke(subsets);
        var achievements = _rc.GetAchievements();
        RememberProgress(achievements);
        AchievementsChanged?.Invoke(achievements);
        var leaderboards = _rc.GetLeaderboards();
        if (leaderboards.Count > 0)
            _logger.LogInformation("Leaderboards: {Count}, {Unsupported} not supported on the DS",
                leaderboards.Count, leaderboards.Count(l => l.IsUnsupported));
        LeaderboardsChanged?.Invoke(leaderboards);
        if (!SendNullTargetsOrPlan())
            return;
        SetState(EngineState.Running, "Running");
        // one player count per set: a subset is a game of its own on RA, and its rates count its own players
        foreach (var set in subsets)
            if (achievements.FirstOrDefault(a => a.SubsetId == set.Id && a.Rarity > 0) is { } any)
                _ = FetchPlayersTotalAsync(info.Hash, set, any.Id);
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

    /// <summary>One r=achievementwondata request for a set's player count (its achievement belongs to the set's own RA
    /// game); the list shows unlock counts with it.</summary>
    private async Task FetchPlayersTotalAsync(string hash, RcSubset set, uint achievementId)
    {
        var user = _rc?.User;
        string? token = _rc?.Token;
        if (user == null || token == null)
            return;
        uint? players = await UnlockCounts.FetchPlayersTotalAsync(_api, _settings.Host, user.Username, token,
            achievementId);
        Thread.Post(() =>
        {
            if (_loadedHash != hash)
                return; // another game by now
            string which = set.IsCore ? "the game" : $"the subset \"{set.Title}\"";
            if (players is uint p)
            {
                _logger.LogInformation("Players of {Which} on RetroAchievements: {Players}", which, p);
                PlayersTotalChanged?.Invoke(set.Id, p);
            }
            else
                _logger.LogWarning("Couldn't get the player count of {Which}; its list shows unlock rates only", which);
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

    /// <summary>
    /// What rcheevos evaluates got smaller (an unlock, Casual after Hardcore): plan again without the reads nothing
    /// needs now. The new plan is sent only if it differs, because evaluation waits until the DS uses a new list.
    /// </summary>
    private void Replan()
    {
        if (_plan == null)
            return;
        var old = _plan;
        BuildPlan();
        if (_plan.Entries.SequenceEqual(old.Entries))
        {
            _plan = old; // keeps the groups seen so far
            _logger.LogInformation("  the watch list stays as it is");
            return;
        }
        SendPlan();
    }

    private void BuildPlan()
    {
        _replanPending = false;
        var memrefs = _rc!.GetMemRefs();
        _plan = WatchPlanner.Build(memrefs, new WatchPlannerOptions
        {
            ExtraReads = _learned,
            FastPayloadMax = _info?.FastPayloadMax ?? RaProtocol.FastPayloadMax,
            Lists = _info?.Lists,
            IndexedPointers = _info is { SupportsIndex: true, Lists: not null },
            MaskedBases = _info?.SupportsMaskedBase == true,
            Units = _info?.Lists != null ? _rc.GetUnits() : [],
        });
        _logger.LogInformation("Watch list: {InUse} memrefs in use ({NotInUse} not) -> {Entries} entries, {PayloadBytes} " +
            "payload bytes ({PlainReads} plain reads, {PointerRoots} pointer roots, {ChainReads} chain reads; {WastedBytes} " +
            "bytes rcheevos doesn't need: pointers read again, merged gaps, padding)",
            memrefs.Count - _plan.NotInUse, _plan.NotInUse, _plan.Entries.Count, _plan.PayloadBytes,
            _plan.AbsoluteReads, _plan.ChainRoots, _plan.ChainLeaves, _plan.WastedBytes);
        foreach (var n in _plan.Notes)
            _logger.LogInformation("  note: {Note}", n);
        foreach (var u in _plan.Unsupported.Take(20))
            _logger.LogInformation("  unsupported: {Read}", u);
        if (_plan.Unsupported.Count > 20)
            _logger.LogInformation("  ... and {More} more unsupported", _plan.Unsupported.Count - 20);
    }

    /// <summary>
    /// A newly loaded game: first the list that reads the bytes behind null pointers once
    /// (<see cref="WatchPlanner.NullTargets"/>), and the plan when each of its groups came (<see cref="OnNullTargets"/>);
    /// the plan right away for a stub without RAW2 lists. False as for <see cref="SendPlan"/>.
    /// </summary>
    private bool SendNullTargetsOrPlan()
    {
        _nullTargets = _plan is { FitsList: true } ? WatchPlanner.NullTargets(_plan) : null;
        if (_nullTargets == null || _link == null)
            return SendPlan();
        _nullTargetsVersion = NextVersion();
        _nullTargetsSentAt = _clock.Elapsed;
        _nullGroupsSeen = new bool[_nullTargets.GroupCount];
        _nullGroupsMissing = _nullTargets.GroupCount;
        try
        {
            foreach (var block in WatchBlock.BuildLong(_nullTargetsVersion, _nullTargets.Entries, 0))
                _link.Send(block);
            _logger.LogInformation("Reading the memory behind null pointers once: {Bytes} bytes in {Packets} packets",
                _nullTargets.PayloadBytes, _nullTargets.GroupCount);
            return true;
        }
        catch (Exception ex)
        {
            _nullTargets = null;
            CloseLink($"write failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// A packet of the null-pointer list: its bytes stay known for the whole game (<see cref="ShadowMemory.Fix"/>), so a
    /// read behind a pointer that is 0 sees the game's own bytes there, as on an emulator. After the last missing group
    /// the plan goes out.
    /// </summary>
    private void OnNullTargets(FramePacket f)
    {
        var group = _nullTargets!.Groups[f.Group];
        if (f.Payload.Length < group.Sum(e => e.Size))
            return;
        WatchPlan.Apply(group, f.Payload, _shadow);
        foreach (var e in group)
            _shadow.Fix(e.Address - ShadowMemory.DsRamBase, e.Size);
        if (!_nullGroupsSeen[f.Group])
        {
            _nullGroupsSeen[f.Group] = true;
            _nullGroupsMissing--;
        }
        if (_nullGroupsMissing > 0)
            return;
        _logger.LogInformation("Memory behind null pointers read in {Seconds:0.00} s: a pointer that is 0 reads the game's " +
            "own bytes, as on an emulator", (_clock.Elapsed - _nullTargetsSentAt).TotalSeconds);
        SendPlan();
    }

    /// <summary>Sends the plan to the stub (ending a null-pointer list still running). False when it went nowhere: no
    /// link, a plan the watch block can't hold (an error, the port stays open), or a write failure (the link closes).</summary>
    private bool SendPlan()
    {
        _nullTargets = null;
        if (_plan == null || _link == null)
            return false;
        if (!_plan.FitsList)
        {
            // not a port problem: closing and reopening the port would send the same plan again, once a second
            SetState(EngineState.Error, _plan.Entries.Count > _plan.MaxEntries
                ? $"{SetTooBigPrefix}{_plan.Entries.Count} memory reads, but the DS can send only {_plan.MaxEntries}. " +
                  "Its achievements can't run on the DS yet."
                : $"{SetTooBigPrefix}{_plan.GroupCount} packets of memory reads, but the DS can send only " +
                  $"{_plan.Lists!.MaxGroups}. Its achievements can't run on the DS yet.");
            return false;
        }
        _planVersion = NextVersion();
        _planSentAt = _clock.Elapsed;
        _planProgressAt = _planSentAt;
        _planBlocksLoaded = 0;
        _groupsSeen = new bool[_plan.GroupCount];
        _groupsMissing = _plan.GroupCount;
        _groupEvaluatedAt = new uint?[_plan.GroupCount];
        _groupMissed = new bool[_plan.GroupCount];
        // a plan sent while a game start is still being primed primes each of its groups (only at the start)
        _groupPrimed = new bool[_plan.GroupCount];
        if (!_primePending)
            Array.Fill(_groupPrimed, true);
        _deltas.Reset(_plan.GroupCount);
        _backlog.Reset(1);
        _shadow.ResetKnown();
        try
        {
            if (_plan.IsLong)
            {
                bool deltas = _info?.SupportsDelta == true;
                // the stub keeps no backlog for a bigger group 0 (a full record wouldn't fit a packet)
                bool backlog = _info?.SupportsBacklog == true && _plan.GroupPayloadLength(0) <= RaProtocol.BacklogGroup0Max;
                var blocks = WatchBlock.BuildLong(_planVersion, _plan.Entries,
                    (deltas ? RaProtocol.Watch2FlagDelta : 0) | (backlog ? RaProtocol.Watch2FlagBacklog : 0));
                foreach (var block in blocks)
                    _link.Send(block);
                _logger.LogInformation("Watch list sent in {Blocks} blocks, {Groups} groups{Deltas}{Backlog}", blocks.Count,
                    _plan.GroupCount, deltas ? ", delta packets on" : "", backlog ? ", backlog on" : "");
            }
            else
                _link.Send(WatchBlock.Build(_planVersion, _plan.Entries));
            // frames of the old list still arriving aren't evaluated, so the new groups can take over now
            _evaluateByGroup = _rc!.SetGroups(_plan.UnitGroups, _plan.GroupCount) && _plan.EvaluatesByGroup;
            if (_plan.EvaluatesByGroup && !_evaluateByGroup)
                _logger.LogWarning("Couldn't set the groups for evaluation; evaluating once per frame on group 0 instead");
            return true;
        }
        catch (Exception ex)
        {
            CloseLink($"write failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>The distinct reads of undelivered bytes since the last learning round, for the log: how many, how many
    /// low in RAM (most likely a null pointer plus an offset), and a spread of examples.</summary>
    private void ReportMisses()
    {
        var reads = _shadow.MissedReads.OrderBy(m => m.Address).ToList();
        int low = reads.Count(m => m.Address < 0x10000);
        int step = Math.Max(1, reads.Count / 12);
        var examples = reads.Where((_, i) => i % step == 0).Take(12).Select(m => $"0x{m.Address:X7}:{m.Bytes}");
        _logger.LogInformation("Misses: {Reads} distinct reads of bytes the DS didn't send ({Low} below 0x10000), e.g. {Examples}",
            reads.Count, low, string.Join(" ", examples));
    }

    /// <summary>
    /// rcheevos read bytes the plan never delivered: an address the planner didn't model (pointer arithmetic it
    /// can't follow). Add them as plain reads. Reads within a chain entry's bare offsets are a null pointer plus offset
    /// and aren't learned (a merged leaf covers more than its first offset), nor are reads in the first bytes of RAM
    /// (<see cref="WatchPlanner.NullPointerArea"/>): a null table pointer plus index × scale lands there.
    /// </summary>
    private void LearnMisses()
    {
        if (_shadow.MissedReads.Count == 0 || _plan == null)
        {
            _missedBefore = [];
            return;
        }
        var relative = _plan.Entries.Where(e => e.Relative && !e.AddsIndex)
                                    .Select(e => (Start: e.Address, End: (ulong)e.Address + (uint)e.Size)).ToList();
        // only reads that missed in the round before too: one the plan lacks misses whenever it is evaluated, while a
        // pointer that changed between two groups' samples sends a read somewhere new for a few frames only (Pokémon
        // SoulSilver at a battle start on hardware, 2026-12-06: such a read was learned for good, and the replan cost
        // the bytes the companion knew)
        var fresh = _shadow.MissedReads
            .Where(m => _missedBefore.Contains(m) && !_learned.Contains(m) && m.Address >= WatchPlanner.NullPointerArea &&
                        !relative.Any(r => m.Address >= r.Start && m.Address + (ulong)m.Bytes <= r.End))
            .Take(MaxLearnedReads - _learned.Count)
            .ToList();
        if (!_lastingMissesReported && _shadow.MissedReads.Where(_missedBefore.Contains).ToList() is { Count: > 0 } lasting)
            ReportLastingMisses(lasting);
        _missedBefore = [.. _shadow.MissedReads];
        _shadow.MissedReads.Clear();
        if (fresh.Count == 0)
            return;
        foreach (var m in fresh)
        {
            _learned.Add(m);
            _logger.LogInformation("Learned read 0x{Address:X7}:{Bytes} (not in the planned list)", m.Address, m.Bytes);
        }
        BuildPlan();
        SendPlan();
    }

    /// <summary>A game start's set was loaded (or the game restarted): its lasting misses may be reported again.</summary>
    private void NewGameStart()
    {
        _gameStartedAt = _clock.Elapsed;
        _lastingMissesReported = false;
        _primePending = true;
        Array.Clear(_groupPrimed);
    }

    /// <summary>
    /// Reads that missed in two learning rounds in a row: a pointer the plan doesn't follow, not one that moved between
    /// two groups' samples (that misses for a few frames). Logged, and raised as <see cref="LastingMisses"/> for the
    /// window's warning, which asks for a report: once per game start, even when the engine learns the reads next.
    /// </summary>
    private void ReportLastingMisses(List<(uint Address, int Bytes)> reads)
    {
        _lastingMissesReported = true;
        var game = _rc?.Game;
        if (game == null || _loadedHash == null)
            return;
        reads.Sort();
        string? richPresence = string.IsNullOrWhiteSpace(_rc!.RichPresence) ? null : _rc.RichPresence;
        var report = new PointerMissReport(game.Title, game.Id, _loadedHash, richPresence,
            _clock.Elapsed - _gameStartedAt, _rc.Hardcore, reads, _userAgent.Current);
        _logger.LogWarning("Reads of memory the DS didn't send kept missing: {Reads} (where in the game: {Where}). " +
            "Some achievements may not unlock; the window asks for a report",
            string.Join(" ", reads.Take(PointerMissReport.ListedReads).Select(m => $"0x{m.Address:X7}:{m.Bytes}")),
            richPresence ?? "no rich presence");
        LastingMisses?.Invoke(report);
    }

    // ---------------- rcheevos events

    private void OnRcEvent(RcEvent e)
    {
        switch (e.Type)
        {
            case RcEventType.AchievementTriggered when e.IsWarning:
                // e.g. "Warning: Unknown Emulator": the server won't take hardcore unlocks from this client
                _logger.LogWarning("Notice from RetroAchievements: {Title} - {Description}", e.Title, e.Description);
                break;
            case RcEventType.AchievementTriggered:
                _logger.LogInformation("UNLOCKED: {Title} ({Points} points) - {Description}", e.Title, e.Points, e.Description);
                _replanPending = true; // its reads may not be needed any more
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
                _logger.LogInformation("All achievements of this game unlocked!");
                break;
            case RcEventType.SubsetCompleted:
                _logger.LogInformation("All achievements of the subset \"{Title}\" unlocked!", e.Title);
                break;
            case RcEventType.ServerError:
                _logger.LogError("Server error ({Title}): {Text}", e.Title, e.Text);
                break;
            case RcEventType.Disconnected:
                _logger.LogWarning("Can't reach RetroAchievements; unlocks are kept and sent later");
                break;
            case RcEventType.Reconnected:
                _logger.LogInformation("RetroAchievements reachable again, pending unlocks sent");
                break;
            case RcEventType.LeaderboardStarted:
            case RcEventType.LeaderboardFailed:
            case RcEventType.LeaderboardSubmitted:
                _logger.LogInformation("Leaderboard {Type}: {Title} {Text}", e.Type, e.Title, e.Text);
                break;
            case RcEventType.LeaderboardScoreboard when e.Scoreboard is { } s:
                _logger.LogInformation("Leaderboard {Title}: submitted {Submitted}, best {Best}, rank {Rank} of {Entries}",
                    e.Title, s.SubmittedScore, s.BestScore, s.NewRank, s.NumEntries);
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
            _logger.Log(state == EngineState.Error ? LogLevel.Error : LogLevel.Information, "[{State}] {Status}", state, message);
            PublishStatus();
        }
    }

    /// <summary>Forgets the frames older than the packets/s window, also while none arrive: packets/s falls to 0 when the DS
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
            linkLost, linkLost ? DateTime.Now - (now - _lastFrame) : null,
            _loginBusy || _passwordLogin, _savedLoginRunning, _loginNotice, _loginStore, _settings.KeepLoggedIn);
    }

    private void PublishStatus()
    {
        _lastStatus = _clock.Elapsed;
        StatusChanged?.Invoke(BuildStatus());
    }

    /// <summary>For analysing a set without a DS: loads a game by hash (after login) and returns the plan.</summary>
    public Task<(RcResult Result, RcGame? Game, IReadOnlyList<MemRef> MemRefs, WatchPlan? Plan)> AnalyzeAsync(string hash) =>
        Thread.Invoke(async () =>
        {
            while (_loginBusy || _passwordLogin)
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
