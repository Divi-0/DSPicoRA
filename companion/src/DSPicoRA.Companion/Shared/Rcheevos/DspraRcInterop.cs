using System.Runtime.InteropServices;

namespace DSPicoRA.Companion.Shared.Rcheevos;

/// <summary>P/Invoke into dspra_rc (companion/native: rcheevos v12.5.0 + dspra_shim.c). Layouts match dspra_shim.h.</summary>
internal static unsafe partial class DspraRcInterop
{
    private const string Lib = "dspra_rc";
    public const int ShimVersion = 10;

    public const int OpLogin = 1, OpLoadGame = 2;

    [StructLayout(LayoutKind.Sequential)]
    public struct Event
    {
        public byte* Title, Description, BadgeUrl, Text;
        public uint Type, Id, Points;
        public float MeasuredPercent;
        public Scoreboard* Scoreboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct LbEntry
    {
        public byte* User;
        public fixed byte Display[24];
        public long Submitted;
        public uint Rank, Index;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Scoreboard
    {
        public LbEntry* TopEntries;
        public fixed byte SubmittedScore[24];
        public fixed byte BestScore[24];
        public uint LeaderboardId, NewRank, NumEntries, NumTopEntries;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Leaderboard
    {
        public byte* Title, Description, TrackerValue;
        public uint Id, State, Format, LowerIsBetter, DisplayOrder, SubsetId;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Subset
    {
        public byte* Title, BadgeUrl;
        public uint Id, GameId, Type, NumAchievements, NumLeaderboards;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct User
    {
        public byte* DisplayName, Username, Token;
        public uint Score, ScoreSoftcore;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Game
    {
        public byte* Title, Hash, BadgeUrl;
        public uint Id, ConsoleId, NumAchievements, NumUnlocked, PointsCore, PointsUnlocked, NumUnsupported;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Achievement
    {
        public byte* Title, Description, BadgeUrl, BadgeLockedUrl;
        public uint Id, Points, State, Category, Bucket, Unlocked;
        public float MeasuredPercent;
        public fixed byte MeasuredProgress[24];
        public uint DisplayOrder, Type;
        public float Rarity, RarityHardcore;
        public long UnlockTime;
        public uint SubsetId;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MemRef
    {
        public uint Kind, Address, Size, ValueType;
        public int Parent;
        public uint ParentOperandType, ModifierType, ModifierOperandType;
        public int ModifierMemRef;
        public uint ModifierConst;
        public uint ParentConst;
        public uint InUse;
        public uint ParentSize, ModifierSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Read
    {
        public uint Address, Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Unit
    {
        public uint Kind, Id;
        public int First, Count;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct UnitGroup
    {
        public uint Kind, Id;
        public int Group;
    }

    [LibraryImport(Lib, EntryPoint = "dspra_shim_version")]
    public static partial int ShimVersionOf();

    [LibraryImport(Lib, EntryPoint = "dspra_rcheevos_version")]
    public static partial byte* RcheevosVersion();

    [LibraryImport(Lib, EntryPoint = "dspra_create")]
    public static partial nint Create(nint ctx,
        delegate* unmanaged[Cdecl]<nint, uint, byte*, uint, uint> read,
        delegate* unmanaged[Cdecl]<nint, int, byte*, byte*, byte*, void> http,
        delegate* unmanaged[Cdecl]<nint, Event*, void> evt,
        delegate* unmanaged[Cdecl]<nint, byte*, void> log,
        delegate* unmanaged[Cdecl]<nint, int, int, byte*, void> done);

    [LibraryImport(Lib, EntryPoint = "dspra_destroy")]
    public static partial void Destroy(nint self);

    [LibraryImport(Lib, EntryPoint = "dspra_http_complete")]
    public static partial void HttpComplete(nint self, int reqId, int status, byte* body, int length);

    [LibraryImport(Lib, EntryPoint = "dspra_user_agent_clause")]
    public static partial int UserAgentClause(nint self, byte* buffer, int size);

    [LibraryImport(Lib, EntryPoint = "dspra_set_host", StringMarshalling = StringMarshalling.Utf8)]
    public static partial void SetHost(nint self, string? host);

    [LibraryImport(Lib, EntryPoint = "dspra_set_hardcore")]
    public static partial void SetHardcore(nint self, int enabled);

    [LibraryImport(Lib, EntryPoint = "dspra_login_password", StringMarshalling = StringMarshalling.Utf8)]
    public static partial void LoginPassword(nint self, string user, string password);

    [LibraryImport(Lib, EntryPoint = "dspra_login_token", StringMarshalling = StringMarshalling.Utf8)]
    public static partial void LoginToken(nint self, string user, string token);

    [LibraryImport(Lib, EntryPoint = "dspra_logout")]
    public static partial void Logout(nint self);

    [LibraryImport(Lib, EntryPoint = "dspra_get_user")]
    public static partial int GetUser(nint self, User* user);

    [LibraryImport(Lib, EntryPoint = "dspra_load_game", StringMarshalling = StringMarshalling.Utf8)]
    public static partial void LoadGame(nint self, string hash);

    [LibraryImport(Lib, EntryPoint = "dspra_unload_game")]
    public static partial void UnloadGame(nint self);

    [LibraryImport(Lib, EntryPoint = "dspra_get_game")]
    public static partial int GetGame(nint self, Game* game);

    [LibraryImport(Lib, EntryPoint = "dspra_get_achievements")]
    public static partial int GetAchievements(nint self, Achievement* output, int max);

    [LibraryImport(Lib, EntryPoint = "dspra_get_leaderboards")]
    public static partial int GetLeaderboards(nint self, Leaderboard* output, int max);

    [LibraryImport(Lib, EntryPoint = "dspra_get_subsets")]
    public static partial int GetSubsets(nint self, Subset* output, int max);

    [LibraryImport(Lib, EntryPoint = "dspra_set_entries_callback")]
    public static partial void SetEntriesCallback(nint self,
        delegate* unmanaged[Cdecl]<nint, int, int, byte*, LbEntry*, int, uint, int, void> callback);

    [LibraryImport(Lib, EntryPoint = "dspra_fetch_leaderboard_entries")]
    public static partial void FetchLeaderboardEntries(nint self, int reqId, uint leaderboardId, uint first, uint count);

    [LibraryImport(Lib, EntryPoint = "dspra_fetch_leaderboard_entries_around_user")]
    public static partial void FetchLeaderboardEntriesAroundUser(nint self, int reqId, uint leaderboardId, uint count);

    [LibraryImport(Lib, EntryPoint = "dspra_get_rich_presence")]
    public static partial int GetRichPresence(nint self, byte* buffer, int size);

    [LibraryImport(Lib, EntryPoint = "dspra_get_memrefs")]
    public static partial int GetMemRefs(nint self, MemRef* output, int max);

    [LibraryImport(Lib, EntryPoint = "dspra_get_unused_pointer_reads")]
    public static partial int GetUnusedPointerReads(nint self, Read* output, int max);

    [LibraryImport(Lib, EntryPoint = "dspra_get_units")]
    public static partial int GetUnits(nint self, Unit* units, int max, int* memrefs, int maxMemRefs, int* totalMemRefs);

    [LibraryImport(Lib, EntryPoint = "dspra_set_groups")]
    public static partial int SetGroups(nint self, UnitGroup* units, int count, int groupCount);

    [LibraryImport(Lib, EntryPoint = "dspra_do_group_frame")]
    public static partial void DoGroupFrame(nint self, int group, uint frames);

    [LibraryImport(Lib, EntryPoint = "dspra_update_group")]
    public static partial int UpdateGroup(nint self, int group);

    [LibraryImport(Lib, EntryPoint = "dspra_evaluate_group")]
    public static partial void EvaluateGroup(nint self, int group, uint frames);

    [LibraryImport(Lib, EntryPoint = "dspra_prime_group")]
    public static partial int PrimeGroup(nint self, int group);

    [LibraryImport(Lib, EntryPoint = "dspra_do_frame")]
    public static partial void DoFrame(nint self);

    [LibraryImport(Lib, EntryPoint = "dspra_idle")]
    public static partial void Idle(nint self);

    [LibraryImport(Lib, EntryPoint = "dspra_reset")]
    public static partial void Reset(nint self);

    public static string? Str(byte* p) => p == null ? null : Marshal.PtrToStringUTF8((nint)p);

    /// <summary>A NUL-terminated string in a fixed char[n] field.</summary>
    public static string Fixed(byte* p, int size) =>
        Marshal.PtrToStringUTF8((nint)p, new ReadOnlySpan<byte>(p, size).IndexOf((byte)0) is var n and >= 0 ? n : size);
}
