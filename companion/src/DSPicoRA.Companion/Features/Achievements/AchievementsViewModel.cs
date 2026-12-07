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
/// The loaded game's achievements: the Achievements page (the set selection, filter, the RA site's sort orders, its
/// header and toolbar), the "Next achievements" rows on Now playing, the sidebar count, and the counts every other text
/// takes from this list. The page's list view toggle belongs to <see cref="LeaderboardsViewModel"/>; this page follows
/// it, and the leaderboards follow the selected set.
/// </summary>
public partial class AchievementsViewModel : ViewModelBase
{
    private readonly CompanionSettings _settings;
    private readonly IBadgeCache _badges;
    private RcGame? _game;
    // each loaded set's player count from RA, by set id: the rows' "1,467 (1,063) of 1,483". A subset is a game of its
    // own on RA, with its own players.
    private readonly Dictionary<uint, uint> _players = [];

    public LeaderboardsViewModel Leaderboards { get; }

    // a new set replaces each list in one change, so the window lays it out once (see RowCollection)
    public RowCollection<AchievementViewModel> All { get; } = [];
    public RowCollection<AchievementViewModel> Next { get; } = [];
    public RowCollection<AchievementViewModel> Filtered { get; } = [];

    /// <summary>The game's achievement sets, the core set first, as the RA game page's set selection lists them.</summary>
    public RowCollection<AchievementSetViewModel> Sets { get; } = [];
    /// <summary>The set the page shows. The site's set selection shows only for a game with more than one set.</summary>
    [ObservableProperty] private AchievementSetViewModel? _selectedSet;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSets))]
    private bool _hasSets;
    /// <summary>The set selection and the selected set's header, above the toolbar (an open leaderboard hides them).</summary>
    public bool ShowSets => HasSets && !Leaderboards.ShowDetail;
    /// <summary>The toggle's achievements chip: the selected set's size.</summary>
    [ObservableProperty] private string _setCountText = "";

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
    /// <summary>The sidebar count: the loaded list's length, every set included.</summary>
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
                OnPropertyChanged(nameof(ShowSets));
                break;
            case nameof(LeaderboardsViewModel.IsLeaderboardView) or nameof(LeaderboardsViewModel.CountText):
                UpdateHeader();
                break;
        }
    }

    partial void OnFilterChanged(int value) => RebuildFiltered();

    partial void OnSelectedSetChanged(AchievementSetViewModel? value) => ApplySelectedSet();

    /// <summary>The page follows the selected set: its rows, its tab, and (as on the site) its leaderboards.</summary>
    private void ApplySelectedSet()
    {
        foreach (var set in Sets)
            set.IsSelected = set == SelectedSet;
        Leaderboards.ShowSet(HasSets ? SelectedSet?.Id : null);
        RebuildFiltered();
    }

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
    /// The game's progress is its core set's, as on RA and in rc_client's own summary: a subset is a game of its own
    /// there, with its own progress (its set header on the Achievements page).
    /// </summary>
    /// <param name="hardcore">The mode rc_client runs in: the server's counts before the list cover only that mode.</param>
    public GameProgress Counts(bool hardcore)
    {
        var core = CoreRows();
        if (core.Count > 0)
        {
            var hc = core.Where(a => a.IsUnlockedHardcore && a.IsOnProfile).ToList();
            var casual = core.Where(a => a.IsUnlockedCasualOnly && a.IsOnProfile).ToList();
            return new GameProgress(core.Count, hc.Count, casual.Count, (uint)core.Sum(a => a.Points),
                (uint)hc.Sum(a => a.Points), (uint)casual.Sum(a => a.Points), core.Count(a => a.IsUnsupported));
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
        UpdateSets();
        UpdateHeader();
        CountsChanged?.Invoke();
    }

    /// <summary>The running game's achievement sets (empty for none), before its lists: the page starts on the core set,
    /// as the RA game page does.</summary>
    public void OnSubsets(IReadOnlyList<RcSubset> sets)
    {
        _players.Clear();
        // the set selection (AlwaysSelected) picks its first tab as soon as the tabs change, which may already be the
        // set chosen below: the page follows explicitly, whichever came first
        HasSets = sets.Count > 1;
        Sets.ReplaceAll(sets.Select(s => new AchievementSetViewModel(s, _badges)).ToList());
        SelectedSet = Sets.FirstOrDefault(s => s.IsCore) ?? Sets.FirstOrDefault();
        ApplySelectedSet();
    }

    public void OnAchievements(IReadOnlyList<RcAchievement> list)
    {
        // a subset's rows carry its title where the page's set selection isn't there to say it (Next achievements)
        var tags = HasSets ? Sets.Where(s => !s.IsCore).ToDictionary(s => s.Id, s => s.Title) : [];
        All.ReplaceAll(list.Select(a =>
        {
            var row = new AchievementViewModel(a, _badges, _settings.Host, tags.GetValueOrDefault(a.SubsetId, ""));
            if (_submits.TryGetValue(a.Id, out var s))
                row.SetSubmit(s.State, s.Reason);
            return row;
        }).ToList());
        HasAchievements = All.Count > 0;
        // the sidebar counts every set's rows; the page and its chip count the selected set's
        CountText = HasAchievements ? All.Count.ToString(CultureInfo.InvariantCulture) : "";
        UpdateSets();

        Next.ReplaceAll(All.Where(a => !a.IsUnlocked && !a.IsUnsupported)
            .OrderByDescending(a => a.HasProgress).ThenByDescending(a => a.Progress).ToList());
        HasNext = Next.Count > 0;
        NextEmptyText = All.Count == 0 ? "The list fills in when a game with an achievement set is running."
            : HasSets ? "Every achievement of this game's sets is unlocked."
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

    /// <summary>A loaded set's player count from RA: its rows get their unlock counts.</summary>
    public void OnPlayersTotal(uint setId, uint players)
    {
        _players[setId] = players;
        ApplyUnlockCounts();
    }

    public void OnNotification(RcEvent e)
    {
        // the progress indicator's achievement: its row follows at once
        if (e.Type is RcEventType.ProgressIndicatorShow or RcEventType.ProgressIndicatorUpdate)
            foreach (var a in All.Where(a => a.Id == e.Id))
                a.UpdateProgress(e.MeasuredPercent, e.Text ?? "");
    }

    /// <summary>Gives each row RA's unlock counts once its set's player count is known (each set's rates count its own
    /// players).</summary>
    private void ApplyUnlockCounts()
    {
        foreach (var set in All.GroupBy(a => a.SubsetId))
        {
            var counts = _game != null && _players.TryGetValue(set.Key, out uint players)
                ? UnlockCounts.FromRates(set.Select(a => a.Source), players)
                : [];
            foreach (var a in set)
                a.SetCounts(counts.TryGetValue(a.Id, out var c) ? c : null);
        }
    }

    /// <summary>The core set's rows: the game's own progress. Every row when the sets aren't known.</summary>
    private List<AchievementViewModel> CoreRows() =>
        HasSets && Sets.FirstOrDefault(s => s.IsCore) is { } core ? All.Where(a => a.SubsetId == core.Id).ToList() : All.ToList();

    /// <summary>The rows the page shows: the selected set's.</summary>
    private List<AchievementViewModel> SetRows() =>
        HasSets && SelectedSet is { } set ? All.Where(a => a.SubsetId == set.Id).ToList() : All.ToList();

    private void UpdateSets()
    {
        foreach (var set in Sets)
            set.Update(HasSets ? All.Where(a => a.SubsetId == set.Id).ToList() : All);
    }

    private void RebuildFiltered()
    {
        var rows = SetRows();
        SetCountText = rows.Count > 0 ? rows.Count.ToString("N0", CultureInfo.InvariantCulture) : "";
        var shown = rows.Where(a => Filter switch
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
        var rows = SetRows();
        int unlocked = rows.Count(a => a.IsUnlocked && a.IsOnProfile);
        Header = Leaderboards.IsLeaderboardView ? $"Leaderboards · {Leaderboards.CountText}"
            : rows.Count == 0 ? "Achievements" : $"Achievements · {unlocked} of {rows.Count} unlocked";
    }
}
