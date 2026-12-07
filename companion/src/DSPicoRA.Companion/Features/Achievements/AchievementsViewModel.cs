using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using DSPicoRA.Companion.Features.Leaderboards;
using DSPicoRA.Companion.Features.Settings;
using DSPicoRA.Companion.Shared;
using DSPicoRA.Companion.Shared.Mvvm;
using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.Features.Achievements;

/// <summary>
/// The loaded set's achievements: the Achievements page (filter, the RA site's sort orders, its header and toolbar), the
/// "Next achievements" rows on Now playing, the sidebar count, and the counts every other text takes from this list.
/// The page's list view toggle belongs to <see cref="LeaderboardsViewModel"/>; this page follows it.
/// </summary>
public partial class AchievementsViewModel : ViewModelBase
{
    private readonly CompanionSettings _settings;
    private readonly IBadgeCache _badges;
    private RcGame? _game;
    // the game's player count from RA, for that game only: the rows' "1,467 (1,063) of 1,483"
    private uint _playersGameId, _playersTotal;

    public LeaderboardsViewModel Leaderboards { get; }

    // a new set replaces each list in one change, so the window lays it out once (see RowCollection)
    public RowCollection<AchievementViewModel> All { get; } = [];
    public RowCollection<AchievementViewModel> Next { get; } = [];
    public RowCollection<AchievementViewModel> Filtered { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowListEmpty), nameof(ShowToolbar))]
    private bool _hasAchievements;
    [ObservableProperty] private bool _hasNext;
    [ObservableProperty] private string _nextEmptyText = "The list fills in when a game with an achievement set is running.";
    /// <summary>0 all, 1 locked, 2 unlocked.</summary>
    [ObservableProperty] private int _filter;
    /// <summary>The RA site's sort orders, in its menu order; the list starts on "Unlocked first" as the site does.</summary>
    public IReadOnlyList<string> SortLabels { get; } = AchievementSort.Orders.Select(o => o.Label).ToList();
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SortDescending))]
    private int _sortIndex;
    /// <summary>RA's sort button points down for the "-" orders, up for the rest.</summary>
    public bool SortDescending =>
        AchievementSort.Orders[Math.Clamp(SortIndex, 0, AchievementSort.Orders.Count - 1)].Key.StartsWith('-');
    [ObservableProperty] private string _header = "Achievements";
    /// <summary>The sidebar count and the toggle's chip: the loaded list's length.</summary>
    [ObservableProperty] private string _countText = "";

    public bool ShowListEmpty => Leaderboards.IsAchievementView && !HasAchievements;
    /// <summary>The toolbar belongs to the lists; an open leaderboard is a page of its own, as on the site.</summary>
    public bool ShowToolbar => HasAchievements && !Leaderboards.ShowDetail;

    public AchievementsViewModel(CompanionSettings settings, LeaderboardsViewModel leaderboards, IBadgeCache badges)
    {
        _settings = settings;
        _badges = badges;
        _sortIndex = AchievementSort.IndexOf(settings.AchievementSort);
        Leaderboards = leaderboards;
        leaderboards.PropertyChanged += OnLeaderboardsChanged;
    }

    private void OnLeaderboardsChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(LeaderboardsViewModel.IsAchievementView):
                OnPropertyChanged(nameof(ShowListEmpty));
                break;
            case nameof(LeaderboardsViewModel.ShowDetail):
                OnPropertyChanged(nameof(ShowToolbar));
                break;
            case nameof(LeaderboardsViewModel.IsLeaderboardView) or nameof(LeaderboardsViewModel.CountText):
                UpdateHeader();
                break;
        }
    }

    partial void OnFilterChanged(int value) => RebuildFiltered();

    partial void OnSortIndexChanged(int value)
    {
        if (value < 0 || value >= AchievementSort.Orders.Count)
            return;
        var key = AchievementSort.Orders[value].Key;
        // the default isn't stored, so a later change of the default reaches users who never picked one
        _settings.AchievementSort = key == AchievementSort.UnlockedFirst ? null : key;
        _settings.Save();
        RebuildFiltered();
    }

    /// <summary>The running game (null for none): the unlock counts and the fallback counts belong to it.</summary>
    public void SetGame(RcGame? game) => _game = game;

    /// <summary>
    /// Every user-facing count comes from one source: the loaded achievement list, the same rows the sidebar count,
    /// the Achievements header and the lists show. Only before the list arrives do the game's server counts stand in.
    /// </summary>
    /// <param name="hardcore">The mode rc_client runs in: the server's counts before the list cover only that mode.</param>
    public GameProgress Counts(bool hardcore)
    {
        if (All.Count > 0)
        {
            var hc = All.Where(a => a.IsUnlockedHardcore && a.IsOnProfile).ToList();
            var casual = All.Where(a => a.IsUnlockedCasualOnly && a.IsOnProfile).ToList();
            return new GameProgress(All.Count, hc.Count, casual.Count, (uint)All.Sum(a => a.Points),
                (uint)hc.Sum(a => a.Points), (uint)casual.Sum(a => a.Points), All.Count(a => a.IsUnsupported));
        }
        var g = _game;
        if (g == null)
            return default;
        return hardcore
            ? new GameProgress((int)g.NumAchievements, (int)g.NumUnlocked, 0, g.PointsCore, g.PointsUnlocked, 0, (int)g.NumUnsupported)
            : new GameProgress((int)g.NumAchievements, 0, (int)g.NumUnlocked, g.PointsCore, 0, g.PointsUnlocked, (int)g.NumUnsupported);
    }

    /// <summary>An unlock's answer changed what counts: the game header follows.</summary>
    public event Action? CountsChanged;

    /// <summary>The submit state of each unlock this session, kept across list rebuilds (the engine republishes the list).</summary>
    private readonly Dictionary<uint, (SubmitState State, string? Reason)> _submits = [];

    /// <summary>Where an unlock of this session stands with RetroAchievements; its row shows it under the date.</summary>
    public void SetSubmit(uint id, SubmitState state, string? reason)
    {
        _submits[id] = (state, reason);
        foreach (var row in All.Where(a => a.Id == id))
            row.SetSubmit(state, reason);
        UpdateHeader();
        CountsChanged?.Invoke();
    }

    public void OnAchievements(IReadOnlyList<RcAchievement> list)
    {
        All.ReplaceAll(list.Select(a =>
        {
            var row = new AchievementViewModel(a, _badges, _settings.Host);
            if (_submits.TryGetValue(a.Id, out var s))
                row.SetSubmit(s.State, s.Reason);
            return row;
        }).ToList());
        HasAchievements = All.Count > 0;
        // the sidebar count and the list header both count the loaded list, so they always agree
        CountText = HasAchievements ? All.Count.ToString(CultureInfo.InvariantCulture) : "";

        Next.ReplaceAll(All.Where(a => !a.IsUnlocked && !a.IsUnsupported)
            .OrderByDescending(a => a.HasProgress).ThenByDescending(a => a.Progress).ToList());
        HasNext = Next.Count > 0;
        NextEmptyText = All.Count == 0 ? "The list fills in when a game with an achievement set is running."
            : "Every achievement of this set is unlocked.";
        RebuildFiltered();
        ApplyUnlockCounts();
    }

    /// <summary>
    /// Every locked row follows its Measured progress while the game runs, not only the one the progress indicator
    /// names. The rows update in place; the lists keep their order, so nothing jumps under the pointer.
    /// </summary>
    public void OnAchievementProgress(IReadOnlyList<RcAchievement> list)
    {
        var byId = list.ToDictionary(a => a.Id);
        foreach (var row in All)
            if (byId.TryGetValue(row.Id, out var a))
                row.SetProgress(a.MeasuredPercent, a.MeasuredProgress);
    }

    public void OnPlayersTotal(uint gameId, uint players)
    {
        _playersGameId = gameId;
        _playersTotal = players;
        ApplyUnlockCounts();
    }

    public void OnNotification(RcEvent e)
    {
        // the progress indicator's achievement: its row follows at once
        if (e.Type is RcEventType.ProgressIndicatorShow or RcEventType.ProgressIndicatorUpdate)
            foreach (var a in All.Where(a => a.Id == e.Id))
                a.UpdateProgress(e.MeasuredPercent, e.Text ?? "");
    }

    /// <summary>Gives each row RA's unlock counts when the running game's player count is known.</summary>
    private void ApplyUnlockCounts()
    {
        var counts = _game != null && _game.Id == _playersGameId
            ? UnlockCounts.FromRates(All.Select(a => a.Source), _playersTotal)
            : [];
        foreach (var a in All)
            a.SetCounts(counts.TryGetValue(a.Id, out var c) ? c : null);
    }

    private void RebuildFiltered()
    {
        var shown = All.Where(a => Filter switch
        {
            1 => !a.IsUnlocked,
            2 => a.IsUnlocked,
            _ => true,
        });
        var key = AchievementSort.Orders[Math.Clamp(SortIndex, 0, AchievementSort.Orders.Count - 1)].Key;
        Filtered.ReplaceAll(AchievementSort.Sort(shown, key, a => a.Source).ToList());
        UpdateHeader();
    }

    private void UpdateHeader()
    {
        // as the game header: an unlock counts once RetroAchievements has it
        int unlocked = All.Count(a => a.IsUnlocked && a.IsOnProfile);
        Header = Leaderboards.IsLeaderboardView ? $"Leaderboards · {Leaderboards.CountText}"
            : All.Count == 0 ? "Achievements" : $"Achievements · {unlocked} of {All.Count} unlocked";
    }
}
