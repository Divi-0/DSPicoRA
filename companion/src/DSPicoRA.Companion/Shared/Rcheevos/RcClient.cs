using System.IO.Abstractions;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using DSPicoRA.Companion.Shared.Http;
using Microsoft.Extensions.Logging;

namespace DSPicoRA.Companion.Shared.Rcheevos;

public sealed record RcResult(int Code, string? Error)
{
    public bool Ok => Code == 0;
}

/// <summary>The logged-in user as the window shows it. The login token isn't in here: it stays in the engine
/// (<see cref="RcClient.Token"/>) and the OS credential store.</summary>
public sealed record RcUser(string DisplayName, string Username, uint Score, uint ScoreSoftcore);

public sealed record RcGame(uint Id, uint ConsoleId, string Title, string Hash, string? BadgeUrl,
    uint NumAchievements, uint NumUnlocked, uint PointsCore, uint PointsUnlocked, uint NumUnsupported);

public sealed record RcAchievement(uint Id, string Title, string Description, uint Points, uint State, uint Category,
    uint Bucket, uint Unlocked, float MeasuredPercent, string MeasuredProgress, string? BadgeUrl, string? BadgeLockedUrl,
    uint DisplayOrder = 0, uint Type = 0, float Rarity = 0, float RarityHardcore = 0, long UnlockTime = 0,
    uint UnlockedModes = 0, uint SubsetId = 0)
{
    // RC_CLIENT_ACHIEVEMENT_STATE_*
    public const uint StateInactive = 0, StateActive = 1, StateUnlocked = 2, StateDisabled = 3;
    // RC_CLIENT_ACHIEVEMENT_BUCKET_* (4 is UNOFFICIAL)
    public const uint BucketUnsupported = 3;
    // RC_CLIENT_ACHIEVEMENT_TYPE_*
    public const uint TypeStandard = 0, TypeMissable = 1, TypeProgression = 2, TypeWin = 3;
    // RC_CLIENT_ACHIEVEMENT_UNLOCKED_* (a hardcore unlock sets both bits)
    public const uint UnlockedSoftcore = 1, UnlockedHardcore = 2;
    /// <summary>
    /// RC_CLIENT_ACHIEVEMENT_WARNING_ID: ids from here on are the server's pseudo-achievements, such as "Warning: Unknown
    /// Emulator" when it won't take hardcore unlocks from this client. rc_client unlocks them itself and never submits
    /// them; they are notices, not achievements.
    /// </summary>
    public const uint WarningId = 101000001;
    /// <summary>Unlocked in the mode rc_client runs in: <see cref="Unlocked"/> holds only that mode's bit (RcClient), and
    /// the state covers the rest (an achievement rc_client disabled keeps its state, but its bit still counts).</summary>
    public bool IsUnlocked => State == StateUnlocked || Unlocked != 0;
    /// <summary>Unlocked in hardcore, whatever mode rc_client runs in (<see cref="UnlockedModes"/> holds both bits).</summary>
    public bool IsUnlockedHardcore => (UnlockedModes & UnlockedHardcore) != 0;
    /// <summary>Unlocked in either mode: in Hardcore, a Casual-only unlock isn't <see cref="IsUnlocked"/>, but RA still shows it.</summary>
    public bool IsUnlockedAnyMode => IsUnlocked || UnlockedModes != 0;
    public bool IsWarning => Id >= WarningId;
}

/// <summary>
/// One achievement set of the loaded game: the core set (the game's own), or a subset the same hash loads with it. A
/// subset is a game of its own on RA (<see cref="GameId"/>), with its own players.
/// </summary>
public sealed record RcSubset(uint Id, uint GameId, string Title, uint Type, string? BadgeUrl, uint NumAchievements,
    uint NumLeaderboards)
{
    // RA's achievement set types (RC_ACHIEVEMENT_SET_TYPE_*)
    public const uint TypeCore = 0, TypeBonus = 1, TypeSpecialty = 2, TypeExclusive = 3;
    public bool IsCore => Type == TypeCore;
}

/// <summary>What became of a group's sample (<see cref="RcClient.DoGroupFrame"/>): evaluated, evaluated although it
/// read bytes the plan didn't deliver, or dropped for that.</summary>
public enum GroupSample { Clean, Missed, Dropped }

/// <summary>RC_CLIENT_EVENT_* (rc_client.h).</summary>
public enum RcEventType
{
    None = 0, AchievementTriggered = 1, LeaderboardStarted = 2, LeaderboardFailed = 3, LeaderboardSubmitted = 4,
    ChallengeIndicatorShow = 5, ChallengeIndicatorHide = 6, ProgressIndicatorShow = 7, ProgressIndicatorHide = 8,
    ProgressIndicatorUpdate = 9, LeaderboardTrackerShow = 10, LeaderboardTrackerHide = 11,
    LeaderboardTrackerUpdate = 12, LeaderboardScoreboard = 13, Reset = 14, GameCompleted = 15, ServerError = 16,
    Disconnected = 17, Reconnected = 18, SubsetCompleted = 19,
}

public sealed record RcEvent(RcEventType Type, uint Id, string? Title, string? Description, string? Text,
    uint Points, float MeasuredPercent, string? BadgeUrl, RcScoreboard? Scoreboard = null)
{
    /// <summary>A server notice that rc_client "unlocked" (<see cref="RcAchievement.WarningId"/>), not a real unlock.</summary>
    public bool IsWarning => Type == RcEventType.AchievementTriggered && Id >= RcAchievement.WarningId;
}

/// <summary>A leaderboard of the loaded game (rc_client_leaderboard_t).</summary>
public sealed record RcLeaderboard(uint Id, string Title, string Description, uint State, uint Format,
    bool LowerIsBetter, uint DisplayOrder, string TrackerValue = "", uint SubsetId = 0)
{
    // RC_CLIENT_LEADERBOARD_STATE_*
    public const uint StateInactive = 0, StateActive = 1, StateTracking = 2, StateDisabled = 3;
    // RC_CLIENT_LEADERBOARD_FORMAT_*
    public const uint FormatTime = 0, FormatScore = 1, FormatValue = 2;
    /// <summary>rc_client disables a leaderboard it can't evaluate here (a read the DS can't deliver, a bad definition).</summary>
    public bool IsUnsupported => State == StateDisabled;
}

/// <summary>One leaderboard entry: the user's display name, the formatted score, rank (ties share it), 1-based index,
/// and the submit time in unix seconds (0 when the server didn't send one).</summary>
public sealed record RcLeaderboardEntry(string User, string Score, uint Rank, uint Index = 0, long Submitted = 0);

/// <summary>A page of a leaderboard's entries; <see cref="UserIndex"/> is the logged-in user's row, -1 if not on it.</summary>
public sealed record RcLeaderboardEntries(IReadOnlyList<RcLeaderboardEntry> Entries, uint TotalEntries, int UserIndex)
{
    public RcLeaderboardEntry? UserEntry => UserIndex >= 0 && UserIndex < Entries.Count ? Entries[UserIndex] : null;
}

/// <summary>The server's answer to a leaderboard submit: what was sent, the user's best, the new rank of the user's best
/// among <see cref="NumEntries"/>, and the board's top entries.</summary>
public sealed record RcScoreboard(uint LeaderboardId, string SubmittedScore, string BestScore, uint NewRank, uint NumEntries,
    IReadOnlyList<RcLeaderboardEntry> TopEntries);

/// <summary>
/// rcheevos rc_client through the dspra shim. Not thread-safe: create it on one thread and make every call there.
/// <paramref name="post"/> must run an action on that same thread later (HTTP answers come back through it).
/// Tasks returned here complete asynchronously, so their continuations never run inside an rcheevos callback.
/// </summary>
public sealed unsafe class RcClient : IDisposable
{
    public const string ClientName = "DSPicoRA";

    private readonly Action<Action> _post;
    private readonly IRaApiClient _api;
    private readonly RaUserAgent _userAgent;
    private readonly ShadowMemory _shadow;
    private readonly IFileSystem _fileSystem;
    private readonly ILogger<RcClient> _logger;
    private GCHandle _self;
    private nint _handle;
    private TaskCompletionSource<RcResult>? _loginTcs, _loadTcs;
    private readonly Dictionary<int, TaskCompletionSource<(RcResult, RcLeaderboardEntries?)>> _entryRequests = [];
    private int _nextEntryRequest;
    private int _unreadableReads;

    public event Action<RcEvent>? EventRaised;
    /// <summary>The server's answer to an unlock: achievement id, accepted, error text.</summary>
    public event Action<uint, bool, string?>? AwardAnswered;

    /// <summary>
    /// The User-Agent of this client's requests now (the app's one <see cref="RaUserAgent"/>): <see cref="ClientUserAgent"/>,
    /// plus the "core" part once a game's stub reported its DS-side build (<see cref="SetStubVersion"/>). Read from any thread.
    /// </summary>
    public string UserAgent => _userAgent.Current;
    public static string RcheevosVersion => DspraRcInterop.Str(DspraRcInterop.RcheevosVersion()) ?? "?";
    /// <summary>Name of the User-Agent's core part: the DS-side build (stub, RA loader, dspicora.nds).</summary>
    public const string CoreName = "dspicora-stub";

    private static string? _clientUserAgent;
    /// <summary>
    /// The User-Agent before any game: <c>DSPicoRA/0.1.0 rcheevos/12.5.0</c>. The last part is what
    /// rc_client_get_user_agent_clause returns in a build without external clients (ours).
    /// </summary>
    public static string ClientUserAgent => _clientUserAgent ??= BuildUserAgent(null);

    /// <summary>
    /// RA's format <c>Name/version (OS) core/version</c> without the optional OS part,
    /// rcheevos' clause last: <c>DSPicoRA/0.1.0 dspicora-stub/0.1.0 rcheevos/12.5.0</c>.
    /// </summary>
    public static string BuildUserAgent(string? stubVersion) =>
        $"{ClientName}/{typeof(RcClient).Assembly.GetName().Version?.ToString(3) ?? "0.0.0"} " +
        (stubVersion != null ? $"{CoreName}/{stubVersion} " : "") +
        $"rcheevos/{RcheevosVersion}";

    /// <inheritdoc cref="RaUserAgent.SetStubVersion"/>
    public void SetStubVersion(string? stubVersion) => _userAgent.SetStubVersion(stubVersion);
    public long HttpRequests { get; private set; }
    /// <summary>Reads rcheevos made of addresses the DS can't deliver (DTCM, outside RAM).</summary>
    public int UnreadableReads => _unreadableReads;

    /// <param name="api">Carries rc_client's server calls.</param>
    /// <param name="userAgent">The app's User-Agent, which the API client's requests carry; the stub version goes into it.</param>
    /// <param name="fileSystem">Where Debug builds save the set data: the real disk, or the tests' MockFileSystem.</param>
    public RcClient(Action<Action> post, IRaApiClient api, RaUserAgent userAgent, ShadowMemory shadow, IFileSystem fileSystem,
        ILogger<RcClient> logger)
    {
        if (DspraRcInterop.ShimVersionOf() != DspraRcInterop.ShimVersion)
            throw new InvalidOperationException("dspra_rc native library has the wrong shim version");
        _post = post;
        _api = api;
        _userAgent = userAgent;
        _shadow = shadow;
        _fileSystem = fileSystem;
        _logger = logger;
        _self = GCHandle.Alloc(this);
        _handle = DspraRcInterop.Create(GCHandle.ToIntPtr(_self), &OnRead, &OnHttp, &OnEvent, &OnLog, &OnDone);
        if (_handle == 0)
            throw new InvalidOperationException("dspra_create failed");
        DspraRcInterop.SetEntriesCallback(_handle, &OnEntries);
    }

    /// <summary>rcheevos' own User-Agent clause, to check <see cref="ClientUserAgent"/> against (tests).</summary>
    public string NativeUserAgentClause()
    {
        var clause = stackalloc byte[128];
        int n = DspraRcInterop.UserAgentClause(_handle, clause, 128);
        return Encoding.UTF8.GetString(clause, Math.Clamp(n, 0, 127));
    }

    public void Dispose()
    {
        if (_handle != 0)
        {
            DspraRcInterop.Destroy(_handle);
            _handle = 0;
        }
        if (_self.IsAllocated)
            _self.Free();
    }

    // ---------------- calls

    public Task<RcResult> LoginWithPasswordAsync(string username, string password)
    {
        _loginTcs = NewTcs();
        DspraRcInterop.LoginPassword(_handle, username, password);
        return _loginTcs.Task;
    }

    /// <summary>Logs in with a token from an earlier password login (login2 with <c>t=</c>, no password).</summary>
    public Task<RcResult> LoginWithTokenAsync(string username, string token)
    {
        _loginTcs = NewTcs();
        DspraRcInterop.LoginToken(_handle, username, token);
        return _loginTcs.Task;
    }

    /// <summary>rcheevos' answers that mean the server refused the login and will again: RC_ACCESS_DENIED,
    /// RC_INVALID_CREDENTIALS, RC_EXPIRED_TOKEN, RC_NOT_FOUND (server code "not_found": the account is gone or renamed)
    /// and RC_INVALID_STATE ("invalid_parameter"/"missing_parameter"). Anything else that fails, RC_API_FAILURE included
    /// (an error without a code, as a server in trouble sends), is the network or the server and may work on a retry.</summary>
    public static bool IsRejectedLogin(int code) => code is -33 or -34 or -35 or -39 or -25;

    public void Logout() => DspraRcInterop.Logout(_handle);

    public Task<RcResult> LoadGameAsync(string hash)
    {
        _loadTcs = NewTcs();
        DspraRcInterop.LoadGame(_handle, hash);
        return _loadTcs.Task;
    }

    public void UnloadGame() => DspraRcInterop.UnloadGame(_handle);
    /// <summary>One frame of rcheevos, then its reads of bytes the plan didn't deliver count as misses, except those
    /// for memrefs the last <see cref="GetMemRefs"/> reported as not in use.</summary>
    public void DoFrame()
    {
        DspraRcInterop.DoFrame(_handle);
        CommitMisses();
    }

    /// <summary>
    /// Evaluates what <see cref="SetGroups"/> put into <paramref name="group"/>, whose payload just went into the shadow:
    /// its memrefs take the new values, compared with the group's last sample, and its achievements and leaderboards run
    /// as <paramref name="frames"/> frames (the VBlanks since that sample), so hit counts follow the game. Group 0 also
    /// updates the memrefs in no group. Without groups this is <see cref="DoFrame"/>.
    /// With <paramref name="mayDrop"/> a sample whose memrefs read bytes the plan didn't deliver is dropped instead
    /// (<see cref="GroupSample.Dropped"/>): no evaluation, no misses, and the group's next sample compares with its last
    /// one. A pointer that changed between the samples of two groups does that for one sample (one group read it new,
    /// the other what was behind it before); a read the plan lacks does it every time.
    /// </summary>
    public GroupSample DoGroupFrame(int group, uint frames, bool mayDrop = false)
    {
        if (DspraRcInterop.UpdateGroup(_handle, group) == 0)
        {
            DspraRcInterop.DoFrame(_handle);
            return CommitMisses() ? GroupSample.Missed : GroupSample.Clean;
        }
        if (mayDrop && _shadow.HasPendingMisses && _shadow.HasMisses(IsUnusedRead()))
        {
            _shadow.DropPending();
            return GroupSample.Dropped;
        }
        DspraRcInterop.EvaluateGroup(_handle, group, frames);
        return CommitMisses() ? GroupSample.Missed : GroupSample.Clean;
    }

    /// <summary>
    /// Takes the sample now in the shadow without evaluating it: the memrefs of <paramref name="group"/> (-1, or without
    /// groups: every memref) take its values as their last sample, and its reads of bytes the plan didn't deliver count
    /// as no misses. For the first sample after a game start: rcheevos starts every memref at 0, so a pointer read with
    /// its delta (<c>I:d0x…</c>, Pokémon HeartGold) would lead behind 0 for one sample, where the DS sent nothing.
    /// </summary>
    public void PrimeGroup(int group)
    {
        DspraRcInterop.PrimeGroup(_handle, group);
        _shadow.DropPending();
    }

    /// <summary>
    /// Evaluates by group from now on (<see cref="DoGroupFrame"/>): each unit with the values of the group its reads
    /// come in. A unit left out (or with group -1) isn't evaluated, except rich presence, which runs in every frame.
    /// An empty list goes back to <see cref="DoFrame"/>. Loading, unloading or resetting the game clears it.
    /// </summary>
    public bool SetGroups(IReadOnlyList<(RcUnitKind Kind, uint Id, int Group)> units, int groupCount)
    {
        var buf = new DspraRcInterop.UnitGroup[units.Count];
        for (int i = 0; i < units.Count; i++)
            buf[i] = new DspraRcInterop.UnitGroup { Kind = (uint)units[i].Kind, Id = units[i].Id, Group = units[i].Group };
        fixed (DspraRcInterop.UnitGroup* p = buf)
            return DspraRcInterop.SetGroups(_handle, p, buf.Length, buf.Length == 0 ? 0 : groupCount) != 0;
    }

    /// <summary>The units rc_client evaluates now, each with the memrefs it reads (indices as in <see cref="GetMemRefs"/>).</summary>
    public List<RcUnit> GetUnits()
    {
        int totalMemRefs;
        int count = DspraRcInterop.GetUnits(_handle, null, 0, null, 0, &totalMemRefs);
        var list = new List<RcUnit>(count);
        if (count == 0)
            return list;
        var units = new DspraRcInterop.Unit[count];
        var indices = new int[Math.Max(1, totalMemRefs)];
        fixed (DspraRcInterop.Unit* u = units)
        fixed (int* m = indices)
            count = Math.Min(count, DspraRcInterop.GetUnits(_handle, u, count, m, indices.Length, &totalMemRefs));
        for (int i = 0; i < count; i++)
        {
            var u = units[i];
            if (u.First < 0 || u.First + u.Count > indices.Length)
                continue; // the set changed between the two calls
            list.Add(new RcUnit((RcUnitKind)u.Kind, u.Id, indices.AsSpan(u.First, u.Count).ToArray()));
        }
        return list;
    }

    /// <summary>Counts the reads since the last call that missed (<see cref="ShadowMemory.CommitMisses"/>); true if any did.</summary>
    private bool CommitMisses()
    {
        if (!_shadow.HasPendingMisses)
            return false;
        long before = _shadow.Misses;
        _shadow.CommitMisses(IsUnusedRead());
        return _shadow.Misses != before;
    }

    /// <summary>Whether a read was made for a memref nothing evaluates (those don't count as misses).</summary>
    private Func<(uint, int), bool> IsUnusedRead()
    {
        HashSet<(uint, int)>? pointerReads = null;
        return read =>
        {
            if (_unusedPlainReads.Contains(read))
                return true;
            pointerReads ??= GetUnusedPointerReads();
            return pointerReads.Contains(read);
        };
    }

    /// <summary>Reads of plain memrefs not in use, from the last <see cref="GetMemRefs"/> (RA address, bytes read).</summary>
    private HashSet<(uint, int)> _unusedPlainReads = [];

    /// <summary>Where the last frame's reads for AddAddress memrefs not in use went (RA address, bytes read).</summary>
    private HashSet<(uint, int)> GetUnusedPointerReads()
    {
        var set = new HashSet<(uint, int)>();
        int count = DspraRcInterop.GetUnusedPointerReads(_handle, null, 0);
        if (count == 0)
            return set;
        var buf = new DspraRcInterop.Read[count];
        fixed (DspraRcInterop.Read* p = buf)
            count = Math.Min(count, DspraRcInterop.GetUnusedPointerReads(_handle, p, count));
        for (int i = 0; i < count; i++)
            set.Add((buf[i].Address, RcConst.ReadBytes((int)buf[i].Size)));
        return set;
    }
    public void Idle() => DspraRcInterop.Idle(_handle);
    public void Reset() => DspraRcInterop.Reset(_handle);
    public void SetHost(string? host) => DspraRcInterop.SetHost(_handle, host);

    /// <summary>rc_client's hardcore switch. The shim creates the client in Casual.</summary>
    public bool Hardcore { get; private set; }

    /// <summary>
    /// Switches rc_client's mode. With a game loaded, turning hardcore on makes rc_client pause evaluation and raise
    /// <see cref="RcEventType.Reset"/> until <see cref="Reset"/> is called: call it only when the game really restarted.
    /// </summary>
    public void SetHardcore(bool enabled)
    {
        if (enabled == Hardcore)
            return;
        Hardcore = enabled;
        DspraRcInterop.SetHardcore(_handle, enabled ? 1 : 0);
    }

    public RcUser? User
    {
        get
        {
            DspraRcInterop.User u;
            if (DspraRcInterop.GetUser(_handle, &u) == 0)
                return null;
            return new RcUser(DspraRcInterop.Str(u.DisplayName) ?? "", DspraRcInterop.Str(u.Username) ?? "", u.Score,
                u.ScoreSoftcore);
        }
    }

    /// <summary>The logged-in user's login token (rc_client's), or null. For the engine only: it goes to the OS
    /// credential store with "Keep me logged in" and into the few requests rc_client doesn't make itself; never into a
    /// status, a log or a file.</summary>
    internal string? Token
    {
        get
        {
            DspraRcInterop.User u;
            if (DspraRcInterop.GetUser(_handle, &u) == 0)
                return null;
            string? token = DspraRcInterop.Str(u.Token);
            return string.IsNullOrEmpty(token) ? null : token;
        }
    }

    public RcGame? Game
    {
        get
        {
            DspraRcInterop.Game g;
            if (DspraRcInterop.GetGame(_handle, &g) == 0)
                return null;
            return new RcGame(g.Id, g.ConsoleId, DspraRcInterop.Str(g.Title) ?? "", DspraRcInterop.Str(g.Hash) ?? "",
                DspraRcInterop.Str(g.BadgeUrl), g.NumAchievements, g.NumUnlocked, g.PointsCore, g.PointsUnlocked,
                g.NumUnsupported);
        }
    }

    public List<RcAchievement> GetAchievements()
    {
        int count = DspraRcInterop.GetAchievements(_handle, null, 0);
        var list = new List<RcAchievement>(count);
        if (count == 0)
            return list;
        var buf = new DspraRcInterop.Achievement[count];
        fixed (DspraRcInterop.Achievement* p = buf)
            count = Math.Min(count, DspraRcInterop.GetAchievements(_handle, p, count));
        // the unlock bit of the mode rc_client runs in: a Casual unlock isn't one in Hardcore (a hardcore one counts in both)
        uint modeBit = Hardcore ? RcAchievement.UnlockedHardcore : RcAchievement.UnlockedSoftcore;
        for (int i = 0; i < count; i++)
        {
            ref var a = ref buf[i];
            if (a.Id >= RcAchievement.WarningId)
                continue; // the server's notices, not part of the set (rc_client's own counts skip them too)
            string progress;
            fixed (byte* mp = a.MeasuredProgress)
                progress = DspraRcInterop.Str(mp) ?? "";
            list.Add(new RcAchievement(a.Id, DspraRcInterop.Str(a.Title) ?? "", DspraRcInterop.Str(a.Description) ?? "", a.Points,
                a.State, a.Category, a.Bucket, a.Unlocked & modeBit, a.MeasuredPercent, progress, DspraRcInterop.Str(a.BadgeUrl),
                DspraRcInterop.Str(a.BadgeLockedUrl), a.DisplayOrder, a.Type, a.Rarity, a.RarityHardcore, a.UnlockTime, a.Unlocked,
                a.SubsetId));
        }
        return list;
    }

    public List<RcLeaderboard> GetLeaderboards()
    {
        int count = DspraRcInterop.GetLeaderboards(_handle, null, 0);
        var list = new List<RcLeaderboard>(count);
        if (count == 0)
            return list;
        var buf = new DspraRcInterop.Leaderboard[count];
        fixed (DspraRcInterop.Leaderboard* p = buf)
            count = Math.Min(count, DspraRcInterop.GetLeaderboards(_handle, p, count));
        for (int i = 0; i < count; i++)
        {
            ref var l = ref buf[i];
            list.Add(new RcLeaderboard(l.Id, DspraRcInterop.Str(l.Title) ?? "", DspraRcInterop.Str(l.Description) ?? "", l.State, l.Format,
                l.LowerIsBetter != 0, l.DisplayOrder, DspraRcInterop.Str(l.TrackerValue) ?? "", l.SubsetId));
        }
        return list;
    }

    /// <summary>The loaded game's achievement sets, the core set first; empty without a game.</summary>
    public List<RcSubset> GetSubsets()
    {
        int count = DspraRcInterop.GetSubsets(_handle, null, 0);
        var list = new List<RcSubset>(count);
        if (count == 0)
            return list;
        var buf = new DspraRcInterop.Subset[count];
        fixed (DspraRcInterop.Subset* p = buf)
            count = Math.Min(count, DspraRcInterop.GetSubsets(_handle, p, count));
        for (int i = 0; i < count; i++)
        {
            ref var s = ref buf[i];
            list.Add(new RcSubset(s.Id, s.GameId, DspraRcInterop.Str(s.Title) ?? "", s.Type, DspraRcInterop.Str(s.BadgeUrl),
                s.NumAchievements, s.NumLeaderboards));
        }
        return list;
    }

    /// <summary><paramref name="count"/> entries of a leaderboard from rank position <paramref name="first"/> (1-based).</summary>
    public Task<(RcResult Result, RcLeaderboardEntries? Entries)> FetchLeaderboardEntriesAsync(uint leaderboardId, uint first, uint count)
    {
        var (id, tcs) = NewEntryRequest();
        DspraRcInterop.FetchLeaderboardEntries(_handle, id, leaderboardId, first, count);
        return tcs.Task;
    }

    /// <summary><paramref name="count"/> entries of a leaderboard around the logged-in user.</summary>
    public Task<(RcResult Result, RcLeaderboardEntries? Entries)> FetchLeaderboardEntriesAroundUserAsync(uint leaderboardId, uint count)
    {
        var (id, tcs) = NewEntryRequest();
        DspraRcInterop.FetchLeaderboardEntriesAroundUser(_handle, id, leaderboardId, count);
        return tcs.Task;
    }

    private (int, TaskCompletionSource<(RcResult, RcLeaderboardEntries?)>) NewEntryRequest()
    {
        int id = ++_nextEntryRequest;
        var tcs = new TaskCompletionSource<(RcResult, RcLeaderboardEntries?)>(TaskCreationOptions.RunContinuationsAsynchronously);
        _entryRequests[id] = tcs;
        return (id, tcs);
    }

    public string? RichPresence
    {
        get
        {
            var buf = stackalloc byte[256];
            int n = DspraRcInterop.GetRichPresence(_handle, buf, 256);
            return n > 0 ? Encoding.UTF8.GetString(buf, Math.Min(n, 255)) : null;
        }
    }

    public List<MemRef> GetMemRefs()
    {
        int count = DspraRcInterop.GetMemRefs(_handle, null, 0);
        var list = new List<MemRef>(count);
        _unusedPlainReads = [];
        if (count == 0)
            return list;
        var buf = new DspraRcInterop.MemRef[count];
        fixed (DspraRcInterop.MemRef* p = buf)
            count = Math.Min(count, DspraRcInterop.GetMemRefs(_handle, p, count));
        for (int i = 0; i < count; i++)
        {
            ref var m = ref buf[i];
            var memref = new MemRef(i, m.Kind == 1, m.Address, (int)m.Size, (int)m.ValueType, m.Parent,
                (int)m.ParentOperandType, (int)m.ModifierType, (int)m.ModifierOperandType, m.ModifierMemRef,
                m.ModifierConst, m.InUse != 0, m.ParentConst,
                m.Kind == 1 ? (int)m.ParentSize : -1, m.Kind == 1 ? (int)m.ModifierSize : -1);
            list.Add(memref);
            if (!memref.InUse && !memref.Modified && memref.ValueType != RcConst.ValueTypeNone)
                _unusedPlainReads.Add((memref.Address, RcConst.ReadBytes(memref.RcSize)));
        }
        return list;
    }

    // ---------------- HTTP

    private void StartRequest(int reqId, string url, string? post, string? contentType)
    {
        uint awardId = AwardIdOf(post);
        _api.SendAsync(url, post, contentType).ContinueWith(t =>
        {
            var answer = t.IsCompletedSuccessfully ? t.Result
                : RaApiResponse.Failed(t.Exception?.GetBaseException().Message ?? "request cancelled");
            _post(() =>
            {
                if (answer.Error != null)
                    _logger.LogWarning("HTTP error: {Error}", answer.Error);
                if (awardId != 0 && answer.Error == null)
                    ReportAward(awardId, answer.Status, answer.Body);
#if DEBUG
                DumpSetData(post, answer.Status, answer.Body);
#endif
                Complete(reqId, answer.Status, answer.Body);
            });
        }, TaskScheduler.Default);
    }

#if DEBUG
    /// <summary>Debug builds only: saves the game-data answer (the set with each achievement's logic, no token in it)
    /// to %LOCALAPPDATA%\DSPicoRA\debug\, to find e.g. which achievements use Measured or Trigger flags. Only the
    /// "patch"/"achievementsets" answers are written; the login answer (which carries the token) never is. It goes
    /// through the app's file system, so test runs write into their MockFileSystem, not the real folder.</summary>
    private void DumpSetData(string? post, int status, byte[] body)
    {
        if (post == null || status != 200 || body.Length == 0)
            return;
        string? kind = post.Contains("r=achievementsets") ? "achievementsets" : post.Contains("r=patch") ? "patch" : null;
        if (kind == null)
            return;
        try
        {
            var fs = _fileSystem;
            var dir = fs.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DSPicoRA", "debug");
            fs.Directory.CreateDirectory(dir);
            var file = fs.Path.Combine(dir, $"{kind}-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            fs.File.WriteAllBytes(file, body);
            _logger.LogDebug("Debug: set data saved to {File}", file);
        }
        catch (Exception ex)
        {
            _logger.LogDebug("Debug: set data not saved: {Error}", ex.Message);
        }
    }
#endif

    /// <summary>The achievement id of an "awardachievement" request (its post data has r=awardachievement and a=id), or 0.</summary>
    internal static uint AwardIdOf(string? post)
    {
        if (post == null || !post.Contains("r=awardachievement"))
            return 0;
        foreach (var part in post.Split('&'))
            if (part.StartsWith("a=") && uint.TryParse(part.AsSpan(2), out var id))
                return id;
        return 0;
    }

    /// <summary>Tells listeners what the server answered to an unlock. Retryable failures (no answer, 5xx) say nothing:
    /// rc_client retries those itself and reports the outage with its Disconnected event.</summary>
    private void ReportAward(uint id, int status, byte[] body)
    {
        if (status != 200)
            return;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            bool ok = root.TryGetProperty("Success", out var s) && s.ValueKind == JsonValueKind.True;
            string? err = root.TryGetProperty("Error", out var e) ? e.GetString() : null;
            // the server answers a repeat unlock with an error, but the achievement is on the profile either way
            if (!ok && err != null && err.Contains("already has", StringComparison.OrdinalIgnoreCase))
                ok = true;
            AwardAnswered?.Invoke(id, ok, ok ? null : err);
        }
        catch (JsonException)
        {
            // not JSON: leave it to rc_client's own error handling
        }
    }

    private void Complete(int reqId, int status, byte[] body)
    {
        if (_handle == 0)
            return;
        var withNul = new byte[body.Length + 1];
        body.CopyTo(withNul, 0);
        fixed (byte* p = withNul)
            DspraRcInterop.HttpComplete(_handle, reqId, status, p, body.Length);
    }

    // ---------------- native callbacks (all on the owner thread, inside a DspraRcInterop call)

    private static RcClient Me(nint ctx) => (RcClient)GCHandle.FromIntPtr(ctx).Target!;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static uint OnRead(nint ctx, uint address, byte* buffer, uint numBytes)
    {
        var me = Me(ctx);
        var span = new Span<byte>(buffer, (int)numBytes);
        var r = me._shadow.Read(address, span);
        if (r == ShadowMemory.ReadResult.Unreadable)
        {
            me._unreadableReads++;
            return 0; // rc_client then disables what depends on it
        }
        return numBytes;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnHttp(nint ctx, int reqId, byte* url, byte* post, byte* contentType)
    {
        var me = Me(ctx);
        me.HttpRequests++;
        me.StartRequest(reqId, DspraRcInterop.Str(url)!, DspraRcInterop.Str(post), DspraRcInterop.Str(contentType));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnEvent(nint ctx, DspraRcInterop.Event* e)
    {
        var me = Me(ctx);
        RcScoreboard? board = null;
        if (e->Scoreboard != null)
        {
            var s = e->Scoreboard;
            var top = new List<RcLeaderboardEntry>((int)s->NumTopEntries);
            for (int i = 0; i < s->NumTopEntries; i++)
                top.Add(Entry(&s->TopEntries[i]));
            board = new RcScoreboard(s->LeaderboardId, DspraRcInterop.Fixed(s->SubmittedScore, 24), DspraRcInterop.Fixed(s->BestScore, 24),
                s->NewRank, s->NumEntries, top);
        }
        var ev = new RcEvent((RcEventType)e->Type, e->Id, DspraRcInterop.Str(e->Title), DspraRcInterop.Str(e->Description),
            DspraRcInterop.Str(e->Text), e->Points, e->MeasuredPercent, DspraRcInterop.Str(e->BadgeUrl), board);
        try { me.EventRaised?.Invoke(ev); } catch (Exception ex) { me._logger.LogError(ex, "Event handler failed"); }
    }

    private static RcLeaderboardEntry Entry(DspraRcInterop.LbEntry* e) =>
        new(DspraRcInterop.Str(e->User) ?? "", DspraRcInterop.Fixed(e->Display, 24), e->Rank, e->Index, e->Submitted);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnEntries(nint ctx, int reqId, int result, byte* error, DspraRcInterop.LbEntry* entries, int count,
        uint total, int userIndex)
    {
        var me = Me(ctx);
        if (!me._entryRequests.Remove(reqId, out var tcs))
            return;
        if (result != 0)
        {
            tcs.TrySetResult((new RcResult(result, DspraRcInterop.Str(error)), null));
            return;
        }
        var list = new List<RcLeaderboardEntry>(count);
        for (int i = 0; i < count; i++)
            list.Add(Entry(&entries[i]));
        tcs.TrySetResult((new RcResult(0, null), new RcLeaderboardEntries(list, total, userIndex)));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnLog(nint ctx, byte* message)
    {
        var me = Me(ctx);
        try { me._logger.LogDebug("rc: {RcMessage}", DspraRcInterop.Str(message)); } catch { /* never throw into native code */ }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnDone(nint ctx, int op, int result, byte* error)
    {
        var me = Me(ctx);
        var r = new RcResult(result, DspraRcInterop.Str(error));
        var tcs = op == DspraRcInterop.OpLogin ? me._loginTcs : me._loadTcs;
        tcs?.TrySetResult(r);
    }

    private static TaskCompletionSource<RcResult> NewTcs() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
