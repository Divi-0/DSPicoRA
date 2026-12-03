using System.Globalization;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using DSPicoRA.Companion.Shared;
using DSPicoRA.Companion.Shared.Mvvm;
using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.Features.Leaderboards;

/// <summary>
/// One row of the leaderboard list, laid out as RAWeb's LeaderboardsListItem: an icon tile, the title, the description,
/// the top entry under a crown, and on the right the user's own entry ("#12 · 0:42.18"). The two entries come from the
/// server (one top-entry and one around-user request), filled in when the list is first shown.
/// </summary>
public partial class LeaderboardViewModel : ViewModelBase
{
    private readonly IBadgeCache _badges;

    public LeaderboardViewModel(RcLeaderboard lb, IBadgeCache badges)
    {
        Source = lb;
        _badges = badges;
    }

    public RcLeaderboard Source { get; }
    public uint Id => Source.Id;
    public string Title => Source.Title;
    public string Description => Source.Description;
    public bool HasDescription => Source.Description.Length > 0;
    /// <summary>rc_client can't evaluate it on the DS: the tile shows RA's "X" and the row says why.</summary>
    public bool IsUnsupported => Source.IsUnsupported;
    public bool IsSupported => !Source.IsUnsupported;

    [ObservableProperty] private bool _hasTopEntry;
    [ObservableProperty] private string _topScore = "";
    [ObservableProperty] private string _topUser = "";
    [ObservableProperty] private Bitmap? _topAvatar;

    [ObservableProperty] private bool _hasUserEntry;
    /// <summary>"#12", as RA writes the user's rank.</summary>
    [ObservableProperty] private string _userRankText = "";
    [ObservableProperty] private string _userScore = "";
    /// <summary>The user's rank for the "My Rank" sort orders; 0 without an entry.</summary>
    public uint UserRank { get; private set; }

    /// <summary>The entries were asked for (successfully or not): the list doesn't ask again this session.</summary>
    public bool EntriesRequested { get; set; }

    public void SetTop(RcLeaderboardEntry? e)
    {
        HasTopEntry = e != null;
        TopScore = e?.Score ?? "";
        TopUser = e?.User ?? "";
        _ = LoadAvatar(e?.User);
    }

    public void SetUser(RcLeaderboardEntry? e)
    {
        HasUserEntry = e is { Rank: > 0 };
        UserRank = e?.Rank ?? 0;
        UserRankText = e is { Rank: > 0 } ? "#" + e.Rank.ToString("N0", CultureInfo.InvariantCulture) : "";
        UserScore = e?.Score ?? "";
    }

    private async Task LoadAvatar(string? user)
    {
        var avatar = await _badges.GetAsync(Avatars.Url(user));
        if (user == TopUser)
            TopAvatar = avatar;
    }
}

/// <summary>One row of a leaderboard's entry table, as on RA's leaderboard page: rank, user, result, date submitted.</summary>
public partial class LeaderboardEntryViewModel : ViewModelBase
{
    public string RankText { get; }
    public string User { get; }
    public string Score { get; }
    public string DateText { get; }
    /// <summary>The logged-in user's row: outlined and bold, as on the site.</summary>
    public bool IsUser { get; }
    /// <summary>The user's own row after the top of the board, apart from it (the site leaves an empty row before it).</summary>
    public bool IsApart { get; }
    [ObservableProperty] private Bitmap? _avatar;

    public LeaderboardEntryViewModel(RcLeaderboardEntry e, bool isUser, IBadgeCache badges, bool isApart = false)
    {
        RankText = e.Rank.ToString("N0", CultureInfo.InvariantCulture);
        User = e.User;
        Score = e.Score;
        // RA's getNiceDate: "02 Dec 2026, 16:58"
        DateText = e.Submitted > 0
            ? DateTimeOffset.FromUnixTimeSeconds(e.Submitted).ToLocalTime().ToString("dd MMM yyyy, HH:mm", CultureInfo.InvariantCulture)
            : "";
        IsUser = isUser;
        IsApart = isApart;
        _ = LoadAvatar(badges);
    }

    private async Task LoadAvatar(IBadgeCache badges) => Avatar = await badges.GetAsync(Avatars.Url(User));
}

/// <summary>RA's user pictures, as the site and rcheevos (rc_client_leaderboard_entry_get_user_image_url) address them.</summary>
public static class Avatars
{
    public static string? Url(string? user) =>
        string.IsNullOrEmpty(user) ? null : $"https://media.retroachievements.org/UserPic/{Uri.EscapeDataString(user)}.png";
}
