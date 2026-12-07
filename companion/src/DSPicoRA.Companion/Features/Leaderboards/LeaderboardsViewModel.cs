using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DSPicoRA.Companion.Features.Account;
using DSPicoRA.Companion.Features.Engine;
using DSPicoRA.Companion.Features.Mode;
using DSPicoRA.Companion.Features.Notifications;
using DSPicoRA.Companion.Shared;
using DSPicoRA.Companion.Shared.Mvvm;
using DSPicoRA.Companion.Shared.Rcheevos;
using Microsoft.Extensions.Logging;

namespace DSPicoRA.Companion.Features.Leaderboards;

/// <summary>A running leaderboard attempt's tracker value.</summary>
public sealed partial class TrackerViewModel : ViewModelBase
{
    public uint Id { get; }
    [ObservableProperty] private string _value;

    public TrackerViewModel(uint id, string value)
    {
        Id = id;
        _value = value;
    }
}

/// <summary>
/// The game's leaderboards: the list view of the Achievements page and one leaderboard's entry page (as on the RA site),
/// and the Leaderboard box on Now playing (running attempts, the last submit's result).
/// </summary>
public partial class LeaderboardsViewModel : ViewModelBase
{
    // RA's leaderboard page shows 50 entries (leaderboardinfo.php c=50)
    private const uint EntriesPerPage = 50;

    private readonly AccountViewModel _account;
    private readonly ModeViewModel _mode;
    private readonly Notifier _notifier;
    private readonly IBadgeCache _badges;
    private readonly ILogger<LeaderboardsViewModel> _logger;
    private readonly Action<int> _showPage;
    private readonly Dictionary<uint, string> _running = [];
    // the game the leaderboard rows belong to: answers for an earlier game are dropped
    private int _generation;
    private bool _fillingEntries;
    // the achievement set the list shows (the Achievements page's set selection); null: every leaderboard
    private uint? _setId;

    // where leaderboard entries come from: the engine (r=lbinfo through rc_client); the demo states swap in sample data
    internal Func<uint, uint, uint, Task<(RcResult Result, RcLeaderboardEntries? Entries)>> FetchEntries;
    internal Func<uint, uint, Task<(RcResult Result, RcLeaderboardEntries? Entries)>> FetchEntriesAroundUser;

    public LeaderboardsViewModel(CompanionEngine engine, AccountViewModel account, ModeViewModel mode, Notifier notifier,
        IBadgeCache badges, ILogger<LeaderboardsViewModel> logger, Action<int> showPage)
    {
        _account = account;
        _mode = mode;
        _notifier = notifier;
        _badges = badges;
        _logger = logger;
        _showPage = showPage;
        FetchEntries = engine.FetchLeaderboardEntriesAsync;
        FetchEntriesAroundUser = engine.FetchLeaderboardEntriesAroundUserAsync;
        mode.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ModeViewModel.HardcoreActive))
                OnPropertyChanged(nameof(ShowBox));
        };
    }

    // the game's leaderboards in the set's order, the selected set's sorted for the list, and the open leaderboard's entries
    public RowCollection<LeaderboardViewModel> All { get; } = [];
    public RowCollection<LeaderboardViewModel> Sorted { get; } = [];
    public RowCollection<LeaderboardEntryViewModel> Entries { get; } = [];

    /// <summary>The running game's badge, for the leaderboard page's header (kept in step with the game's by the shell).</summary>
    [ObservableProperty] private Bitmap? _gameBadge;

    // ---------------- the Achievements page's list view toggle

    // RA's list view toggle on the toolbar: 0 the achievements, 1 the leaderboards (GameListViewSelectToggleGroup)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAchievementView), nameof(IsLeaderboardView), nameof(ShowList), nameof(ShowDetail),
        nameof(ViewToggleIndex))]
    private int _listView;
    public bool IsAchievementView => ListView == 0;
    public bool IsLeaderboardView => ListView == 1;
    /// <summary>The toggle's items in the site's desktop order: leaderboards, then achievements.</summary>
    public int ViewToggleIndex
    {
        get => IsLeaderboardView ? 0 : 1;
        set => ListView = value == 0 ? 1 : 0;
    }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowViewToggle))]
    private bool _hasLeaderboards;
    /// <summary>The toggle shows only for a game with leaderboards, as on the site.</summary>
    public bool ShowViewToggle => HasLeaderboards;
    [ObservableProperty] private string _countText = "";

    partial void OnListViewChanged(int value)
    {
        SelectedLeaderboard = null;
        if (value == 1)
            _ = FillEntriesAsync();
    }

    // ---------------- the list and one leaderboard's page

    public IReadOnlyList<string> SortLabels { get; } = LeaderboardSort.Orders.Select(o => o.Label).ToList();
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SortDescending))]
    private int _sortIndex;
    public bool SortDescending => LeaderboardSort.Orders[Math.Clamp(SortIndex, 0, LeaderboardSort.Orders.Count - 1)].Key.StartsWith('-');

    partial void OnSortIndexChanged(int value) => Rebuild();

    /// <summary>The leaderboard whose entries are open (RA's leaderboard page), null for the list.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowList), nameof(ShowDetail))]
    private LeaderboardViewModel? _selectedLeaderboard;
    public bool ShowList => IsLeaderboardView && SelectedLeaderboard == null;
    public bool ShowDetail => IsLeaderboardView && SelectedLeaderboard != null;
    /// <summary>"1,234 entries" under the open leaderboard's title.</summary>
    [ObservableProperty] private string _entriesText = "";
    /// <summary>While the entries load, or why they didn't; empty when the table shows.</summary>
    [ObservableProperty] private string _detailNote = "";
    [ObservableProperty] private bool _detailFailed;

    [RelayCommand]
    private Task ShowLeaderboard(LeaderboardViewModel lb) => OpenAsync(lb);

    [RelayCommand]
    private void BackToLeaderboards() => SelectedLeaderboard = null;

    /// <summary>The Leaderboard box's link: the Achievements page in its leaderboards view.</summary>
    [RelayCommand]
    private void BrowseLeaderboards()
    {
        ListView = 1;
        _showPage(Pages.Achievements);
    }

    // ---------------- the Leaderboard box on Now playing

    public ObservableCollection<TrackerViewModel> Trackers { get; } = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowResult), nameof(ShowEmpty), nameof(ShowBox))]
    private bool _hasTrackers;
    [ObservableProperty] private string _runningText = "";
    // after a submit: the server's scoreboard (rank among the entries, the user's best)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowResult), nameof(ShowEmpty), nameof(ShowBox))]
    private bool _hasResult;
    public bool ShowResult => HasResult && !HasTrackers;
    public bool ShowEmpty => !HasResult && !HasTrackers;
    [ObservableProperty] private string _resultTitle = "";
    [ObservableProperty] private string _resultRank = "";
    [ObservableProperty] private string _resultText = "";
    public string EmptyText => "No leaderboard attempt running.";
    /// <summary>rcheevos runs leaderboards in Hardcore only: in Casual the box would only ever say so, so it gives its
    /// column to Last unlock (Settings' Mode box says leaderboards need Hardcore). A result already on it stays.</summary>
    public bool ShowBox => _mode.HardcoreActive || HasTrackers || HasResult;

    // ---------------- engine events

    public void OnLeaderboards(IReadOnlyList<RcLeaderboard> list)
    {
        _generation++;
        SelectedLeaderboard = null;
        Entries.ReplaceAll([]);
        All.ReplaceAll(list.Select(l => new LeaderboardViewModel(l, _badges)).ToList());
        ApplySet();
        if (IsLeaderboardView)
            _ = FillEntriesAsync();
    }

    /// <summary>
    /// The achievement set whose leaderboards the list shows (null: every leaderboard), as the RA game page's set
    /// selection switches them. The toggle, its count and the entries round follow the set.
    /// </summary>
    public void ShowSet(uint? setId)
    {
        if (_setId == setId)
            return;
        _setId = setId;
        SelectedLeaderboard = null;
        ApplySet();
        if (IsLeaderboardView)
            _ = FillEntriesAsync();
    }

    /// <summary>The selected set's leaderboards.</summary>
    private List<LeaderboardViewModel> SetRows() =>
        _setId is uint id ? All.Where(l => l.Source.SubsetId == id).ToList() : All.ToList();

    private void ApplySet()
    {
        int count = SetRows().Count;
        HasLeaderboards = count > 0;
        CountText = count.ToString("N0", CultureInfo.InvariantCulture);
        if (!HasLeaderboards)
            ListView = 0; // as on the site: no leaderboards, no leaderboards view
        Rebuild();
    }

    public void OnNotification(RcEvent e)
    {
        switch (e.Type)
        {
            case RcEventType.LeaderboardStarted:
                _running[e.Id] = e.Title ?? "";
                UpdateRunning();
                _notifier.Toast(new ToastModel(ToastKind.Leaderboard, "Leaderboard attempt started", e.Title ?? "", e.Description, null));
                break;
            case RcEventType.LeaderboardFailed:
                _running.Remove(e.Id);
                UpdateRunning();
                _notifier.Toast(new ToastModel(ToastKind.LeaderboardFailed, "Leaderboard attempt failed", e.Title ?? "", null, null));
                break;
            case RcEventType.LeaderboardSubmitted:
                _running.Remove(e.Id);
                UpdateRunning();
                _notifier.Toast(new ToastModel(ToastKind.Leaderboard, "Leaderboard entry submitted", e.Title ?? "",
                    string.IsNullOrEmpty(e.Text) ? null : $"Your result: {e.Text}", null));
                break;

            case RcEventType.LeaderboardScoreboard when e.Scoreboard is { } board:
                OnScoreboard(e, board);
                break;

            case RcEventType.LeaderboardTrackerShow:
                if (Trackers.All(t => t.Id != e.Id))
                    Trackers.Add(new TrackerViewModel(e.Id, e.Text ?? ""));
                HasTrackers = true;
                break;
            case RcEventType.LeaderboardTrackerUpdate:
                foreach (var t in Trackers.Where(t => t.Id == e.Id))
                    t.Value = e.Text ?? "";
                break;
            case RcEventType.LeaderboardTrackerHide:
                foreach (var t in Trackers.Where(t => t.Id == e.Id).ToList())
                    Trackers.Remove(t);
                HasTrackers = Trackers.Count > 0;
                break;

            case RcEventType.Reset:
                Trackers.Clear();
                HasTrackers = false;
                _running.Clear();
                UpdateRunning();
                break;
        }
    }

    private void Rebuild()
    {
        var key = LeaderboardSort.Orders[Math.Clamp(SortIndex, 0, LeaderboardSort.Orders.Count - 1)].Key;
        Sorted.ReplaceAll(LeaderboardSort.Sort(SetRows(), key, l => l.Source, l => l.UserRank));
    }

    /// <summary>
    /// The list's top entry and the user's own entry per leaderboard, as the site shows them: asked for the first time the
    /// leaderboards view opens in a game, one request at a time (two per leaderboard), then kept for the session. A failed
    /// request stops the round; the next visit to the view picks up where it stopped. Only the selected set's
    /// leaderboards are asked for (a subset can have hundreds); another set gets its round when it is selected.
    /// </summary>
    private async Task FillEntriesAsync()
    {
        if (_fillingEntries)
            return;
        _fillingEntries = true;
        int generation = _generation;
        uint? setId = _setId;
        try
        {
            foreach (var lb in SetRows())
            {
                if (setId != _setId)
                    return; // another set selected meanwhile: its round starts below
                if (lb.EntriesRequested)
                    continue;
                var top = await FetchEntries(lb.Id, 1, 1);
                if (generation != _generation)
                    return;
                if (!top.Result.Ok)
                {
                    _logger.LogWarning("Leaderboard {Id}: entries not available ({Error})", lb.Id, top.Result.Error);
                    return;
                }
                lb.SetTop(top.Entries?.Entries.FirstOrDefault());
                var mine = await FetchEntriesAroundUser(lb.Id, 1);
                if (generation != _generation)
                    return;
                if (!mine.Result.Ok)
                    return;
                lb.SetUser(mine.Entries?.UserEntry);
                lb.EntriesRequested = true;
                if (LeaderboardSort.Orders[SortIndex].Key.EndsWith("rank", StringComparison.Ordinal))
                    Rebuild();
            }
        }
        finally
        {
            _fillingEntries = false;
            // another game or set arrived while this round waited: its rows get their round now
            if ((generation != _generation || setId != _setId) && IsLeaderboardView)
                _ = FillEntriesAsync();
        }
    }

    /// <summary>RA's leaderboard page in the list's place: the first 50 entries, and the user's own row apart below them
    /// when it isn't among them. Asked for each time a leaderboard opens, so it shows the board as it is now.</summary>
    private async Task OpenAsync(LeaderboardViewModel lb)
    {
        int generation = _generation;
        SelectedLeaderboard = lb;
        Entries.ReplaceAll([]);
        EntriesText = "";
        DetailFailed = false;
        DetailNote = "Loading the entries…";
        var page = await FetchEntries(lb.Id, 1, EntriesPerPage);
        if (generation != _generation || SelectedLeaderboard != lb)
            return;
        if (!page.Result.Ok || page.Entries == null)
        {
            DetailFailed = true;
            DetailNote = $"The entries didn't load: {page.Result.Error ?? "no answer from RetroAchievements"}";
            return;
        }
        var e = page.Entries;
        var rows = e.Entries.Select((x, i) => new LeaderboardEntryViewModel(x, i == e.UserIndex, _badges)).ToList();
        var userEntry = e.UserEntry;
        if (userEntry == null && _account.IsLoggedIn)
        {
            var mine = await FetchEntriesAroundUser(lb.Id, 1);
            if (generation != _generation || SelectedLeaderboard != lb)
                return;
            userEntry = mine.Entries?.UserEntry;
            if (userEntry != null)
                rows.Add(new LeaderboardEntryViewModel(userEntry, isUser: true, _badges, isApart: true));
        }
        Entries.ReplaceAll(rows);
        EntriesText = e.TotalEntries == 1 ? "1 entry" : $"{e.TotalEntries.ToString("N0", CultureInfo.InvariantCulture)} entries";
        DetailNote = rows.Count == 0 ? "No entries yet." : "";
        // the list's row shows the same as the page now
        lb.SetTop(e.Entries.FirstOrDefault());
        lb.SetUser(userEntry);
        lb.EntriesRequested = true;
    }

    /// <summary>The server's scoreboard after a submit: the row, the open page and the Now playing box follow it.</summary>
    private void OnScoreboard(RcEvent e, RcScoreboard s)
    {
        var lb = All.FirstOrDefault(l => l.Id == s.LeaderboardId);
        if (lb != null)
        {
            if (s.TopEntries.Count > 0)
                lb.SetTop(s.TopEntries[0]);
            lb.SetUser(new RcLeaderboardEntry(_account.UserName, s.BestScore, s.NewRank));
            lb.EntriesRequested = true;
            Rebuild();
            if (SelectedLeaderboard == lb)
                _ = OpenAsync(lb);
        }
        string rank = $"#{s.NewRank.ToString("N0", CultureInfo.InvariantCulture)}";
        string of = s.NumEntries.ToString("N0", CultureInfo.InvariantCulture);
        HasResult = true;
        ResultTitle = e.Title ?? lb?.Title ?? "";
        ResultRank = s.NewRank > 0 ? $"{rank} of {of}" : "";
        ResultText = s.SubmittedScore == s.BestScore
            ? $"Your result {s.SubmittedScore} is your best"
            : $"Your result {s.SubmittedScore} · your best {s.BestScore}";
        _notifier.Toast(new ToastModel(ToastKind.Leaderboard,
            s.NewRank > 0 ? $"Rank {rank} of {of}" : "Leaderboard entry recorded", ResultTitle, ResultText, null));
    }

    private void UpdateRunning() =>
        RunningText = _running.Count == 0 ? "" : string.Join(" · ", _running.Values);
}
