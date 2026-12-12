using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DSPicoRA.Companion.Features.Account;
using DSPicoRA.Companion.Features.Achievements;
using DSPicoRA.Companion.Features.Connection;
using DSPicoRA.Companion.Features.Engine;
using DSPicoRA.Companion.Features.Leaderboards;
using DSPicoRA.Companion.Features.Logs;
using DSPicoRA.Companion.Features.Mode;
using DSPicoRA.Companion.Features.Notifications;
using DSPicoRA.Companion.Features.NowPlaying;
using DSPicoRA.Companion.Features.PointerMisses;
using DSPicoRA.Companion.Features.Settings;
using DSPicoRA.Companion.Features.Setup;
using DSPicoRA.Companion.Shared;
using DSPicoRA.Companion.Shared.Logging;
using DSPicoRA.Companion.Shared.Mvvm;
using DSPicoRA.Companion.Shared.Rcheevos;
using Microsoft.Extensions.Logging;

namespace DSPicoRA.Companion.Shell;

/// <summary>
/// The main window's view model: composes the features' view models, keeps the page navigation, and hands each engine
/// event (raised on the engine thread) to the features on the UI thread.
/// </summary>
public partial class MainWindowViewModel : ViewModelBase
{
    private readonly Notifier _notifier;

    public ConnectionViewModel Connection { get; }
    public AccountViewModel Account { get; }
    public ModeViewModel Mode { get; }
    public SetupViewModel Setup { get; }
    public GameViewModel Game { get; }
    public NowPlayingViewModel NowPlaying { get; }
    public AchievementsViewModel Achievements { get; }
    public LeaderboardsViewModel Leaderboards { get; }
    public LogsViewModel Logs { get; }
    public SettingsViewModel Settings { get; }
    public PointerMissViewModel PointerMisses { get; } = new();

    /// <summary>Raised on the UI thread for events worth a popup (unlocks, leaderboards, game start).</summary>
    public event Action<ToastModel>? ToastRequested
    {
        add => _notifier.ToastRequested += value;
        remove => _notifier.ToastRequested -= value;
    }

    /// <summary>Raised on the UI thread when an unlock's popup has news (RetroAchievements answered).</summary>
    public event Action<ToastModel>? ToastUpdated
    {
        add => _notifier.ToastUpdated += value;
        remove => _notifier.ToastUpdated -= value;
    }

    // ---------------- screen readers: popups are windows that never take the focus, so the main window reads them out

    /// <summary>The last popup's text, for screen readers (an invisible live region in the window).</summary>
    [ObservableProperty] private string _announcement = "";
    /// <summary>The same for a popup that needs attention at once: a refused unlock.</summary>
    [ObservableProperty] private string _urgentAnnouncement = "";

    private void Announce(ToastModel t)
    {
        string text = string.Join(". ", new[] { t.Event, t.Title, t.Body }.Where(s => !string.IsNullOrWhiteSpace(s)));
        // cleared first: the same text twice in a row is still read twice
        if (t.Kind == ToastKind.UnlockRejected)
        {
            UrgentAnnouncement = "";
            UrgentAnnouncement = text;
        }
        else
        {
            Announcement = "";
            Announcement = text;
        }
    }

    // navigation: the sidebar's selected index (Shared/Pages)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNowPlaying), nameof(IsAchievementsPage), nameof(IsLogsPage), nameof(IsSettingsPage))]
    private int _pageIndex;
    public bool IsNowPlaying => PageIndex == Pages.NowPlaying;
    public bool IsAchievementsPage => PageIndex == Pages.Achievements;
    public bool IsLogsPage => PageIndex == Pages.Logs;
    public bool IsSettingsPage => PageIndex == Pages.Settings;

    public MainWindowViewModel(CompanionEngine engine, CompanionSettings settings, NotificationSound sound,
        IBadgeCache badges, ILogFeed logFeed, ILogger<LeaderboardsViewModel> leaderboardsLogger)
    {
        Action<int> showPage = page => PageIndex = page;
        _notifier = new Notifier(sound, settings);
        _notifier.ToastRequested += Announce;
        _notifier.ToastUpdated += Announce;
        Connection = new ConnectionViewModel();
        Logs = new LogsViewModel();
        Account = new AccountViewModel(engine, settings, () => NowPlaying?.UnsentUnlocks ?? 0);
        Mode = new ModeViewModel(engine, settings);
        Leaderboards = new LeaderboardsViewModel(engine, Account, Mode, _notifier, badges, leaderboardsLogger, showPage);
        Achievements = new AchievementsViewModel(settings, Leaderboards, badges);
        Game = new GameViewModel(Achievements, Mode, _notifier, badges);
        // an unlock counts in the header once RetroAchievements has taken it
        Achievements.CountsChanged += Game.UpdateCounts;
        Setup = new SetupViewModel(Account, showPage);
        NowPlaying = new NowPlayingViewModel(settings, Game, Achievements, Leaderboards, Setup, Mode, _notifier, badges, showPage);
        Settings = new SettingsViewModel(engine, settings, Account, Mode, showPage);
        // the leaderboard page's header shows the game's badge
        Game.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(GameViewModel.Badge))
                Leaderboards.GameBadge = Game.Badge;
        };

        // every ILogger of the app, from whatever thread logged
        logFeed.LineWritten += (_, line) => Dispatcher.UIThread.Post(() => AddLog(line));
        engine.StatusChanged += s => Dispatcher.UIThread.Post(() => OnStatus(s));
        engine.AwardAnswered += (id, ok, error) => Dispatcher.UIThread.Post(() => OnAward(id, ok, error));
        engine.SubsetsChanged += sets => Dispatcher.UIThread.Post(() => OnSubsets(sets));
        engine.AchievementsChanged += list => Dispatcher.UIThread.Post(() => OnAchievements(list));
        engine.AchievementProgressChanged += list => Dispatcher.UIThread.Post(() => OnAchievementProgress(list));
        engine.LeaderboardsChanged += list => Dispatcher.UIThread.Post(() => OnLeaderboards(list));
        engine.PlayersTotalChanged += (set, players) => Dispatcher.UIThread.Post(() => OnPlayersTotal(set, players));
        engine.Notification += e => Dispatcher.UIThread.Post(() => _ = OnNotification(e));
        engine.LastingMisses += report => Dispatcher.UIThread.Post(() => OnLastingMisses(report));
        // the close dialog follows the unlocks on their way, and goes once RetroAchievements has answered them all
        NowPlaying.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(NowPlayingViewModel.UnsentUnlocks))
                return;
            Account.OnUnsentUnlocksChanged();
            if (!ShowCloseDialog)
                return;
            if (NowPlaying.UnsentUnlocks == 0)
                ShowCloseDialog = false;
            else
                OnCloseDialogTextChanged();
        };
    }

    // ---------------- closing with unlocks on their way (rc_client's queue goes with the app)

    [ObservableProperty] private bool _showCloseDialog;
    /// <summary>The user chose "Close anyway": the window closes without asking again.</summary>
    public bool CloseConfirmed { get; private set; }
    /// <summary>Raised when the user chose "Close anyway": the window closes itself.</summary>
    public event Action? CloseAnywayRequested;

    public string CloseDialogTitle => NowPlaying.UnsentUnlocks == 1
        ? "1 unlock hasn't reached RetroAchievements yet"
        : $"{NowPlaying.UnsentUnlocks} unlocks haven't reached RetroAchievements yet";

    public string CloseDialogText => NowPlaying.UnsentUnlocks == 1
        ? "If you close the companion now, you lose the unlock that hasn't been sent yet, and it won't count on your profile. " +
          "Keep the window open until RetroAchievements has taken it."
        : "If you close the companion now, you lose the unlocks that haven't been sent yet, and they won't count on your profile. " +
          "Keep the window open until RetroAchievements has taken them.";

    private void OnCloseDialogTextChanged()
    {
        OnPropertyChanged(nameof(CloseDialogTitle));
        OnPropertyChanged(nameof(CloseDialogText));
    }

    /// <summary>The window is about to close: true (and the dialog opens) while unlocks are still on their way.</summary>
    public bool AskBeforeClosing()
    {
        if (CloseConfirmed || NowPlaying.UnsentUnlocks == 0)
            return false;
        OnCloseDialogTextChanged();
        ShowCloseDialog = true;
        return true;
    }

    [RelayCommand]
    private void KeepOpen() => ShowCloseDialog = false;

    [RelayCommand]
    private void CloseAnyway()
    {
        CloseConfirmed = true;
        ShowCloseDialog = false;
        CloseAnywayRequested?.Invoke();
    }

    // ---------------- engine events (UI thread; the demo states call these directly)

    internal void OnStatus(EngineStatus s)
    {
        var d = LinkDiagnosis.Of(s);
        Connection.Apply(s, d);
        Mode.Apply(s);
        Account.Apply(s);
        Achievements.SetGame(s.Game);
        Game.Apply(s);
        Setup.Apply(s, d);
        NowPlaying.Apply(s);
        Logs.Apply(s);
    }

    internal void OnSubsets(IReadOnlyList<RcSubset> sets) => Achievements.OnSubsets(sets);

    internal void OnAchievements(IReadOnlyList<RcAchievement> list)
    {
        Achievements.OnAchievements(list);
        Game.UpdateCounts();
        NowPlaying.OnAchievementProgress(list);
    }

    internal void OnAchievementProgress(IReadOnlyList<RcAchievement> list)
    {
        Achievements.OnAchievementProgress(list);
        NowPlaying.OnAchievementProgress(list);
    }

    internal void OnLeaderboards(IReadOnlyList<RcLeaderboard> list) => Leaderboards.OnLeaderboards(list);

    internal void OnPlayersTotal(uint setId, uint players) => Achievements.OnPlayersTotal(setId, players);

    internal void OnAward(uint id, bool ok, string? error) => NowPlaying.OnAward(id, ok, error);

    internal Task OnNotification(RcEvent e)
    {
        Achievements.OnNotification(e);
        Leaderboards.OnNotification(e);
        return NowPlaying.OnNotificationAsync(e);
    }

    internal void OnLastingMisses(PointerMissReport report) => PointerMisses.Show(report);

    internal void AddLog(string line) => Logs.Add(line);
}
