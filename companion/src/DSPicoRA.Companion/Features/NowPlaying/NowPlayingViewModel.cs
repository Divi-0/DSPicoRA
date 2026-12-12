using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DSPicoRA.Companion.Features.Achievements;
using DSPicoRA.Companion.Features.Engine;
using DSPicoRA.Companion.Features.Leaderboards;
using DSPicoRA.Companion.Features.Mode;
using DSPicoRA.Companion.Features.Notifications;
using DSPicoRA.Companion.Features.Settings;
using DSPicoRA.Companion.Features.Setup;
using DSPicoRA.Companion.Shared;
using DSPicoRA.Companion.Shared.Mvvm;
using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.Features.NowPlaying;

/// <summary>An achievement's active challenge indicator.</summary>
public sealed partial class ChallengeViewModel : ViewModelBase
{
    public uint Id { get; }
    public string Title { get; }
    /// <summary>The achievement's page on RetroAchievements; the badge links to it.</summary>
    public Uri PageUrl { get; }
    [ObservableProperty] private Bitmap? _badge;

    public ChallengeViewModel(uint id, string title, string? host)
    {
        Id = id;
        Title = title;
        PageUrl = RaSite.AchievementPage(host, id);
    }
}

/// <summary>
/// The Now playing page: the game header, the last unlock, what is in progress, and the lower box (the next achievements
/// while a game runs, the setup strip before), plus the session line in the footer. The Leaderboard box and the rows are
/// the leaderboards' and achievements' own.
/// </summary>
public partial class NowPlayingViewModel : ViewModelBase
{
    private readonly CompanionSettings _settings;
    private readonly ModeViewModel _mode;
    private readonly Notifier _notifier;
    private readonly IBadgeCache _badges;
    private readonly Action<int> _showPage;
    private uint _lastUnlockId;
    private DateTime? _sessionStart;
    /// <summary>Every unlock of this session, oldest first, with RetroAchievements' answer to each.</summary>
    private readonly List<SessionUnlockViewModel> _unlocks = [];
    /// <summary>rc_client lost the server: new unlocks wait until it is back.</summary>
    private bool _offline;
    private const int EarlierShown = 2;

    public GameViewModel Game { get; }
    public AchievementsViewModel Achievements { get; }
    public LeaderboardsViewModel Leaderboards { get; }
    public SetupViewModel Setup { get; }

    /// <summary>Raised on the UI thread when a new unlock lands in the "Last unlock" box.</summary>
    public event Action? LastUnlockArrived;

    public NowPlayingViewModel(CompanionSettings settings, GameViewModel game, AchievementsViewModel achievements,
        LeaderboardsViewModel leaderboards, SetupViewModel setup, ModeViewModel mode, Notifier notifier, IBadgeCache badges,
        Action<int> showPage)
    {
        _settings = settings;
        _badges = badges;
        Game = game;
        Achievements = achievements;
        Leaderboards = leaderboards;
        Setup = setup;
        _mode = mode;
        _notifier = notifier;
        _showPage = showPage;
        game.PropertyChanged += OnLowerBoxInputChanged;
        achievements.PropertyChanged += OnLowerBoxInputChanged;
        leaderboards.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LeaderboardsViewModel.ShowBox))
                OnPropertyChanged(nameof(LastUnlockSpan));
        };
    }

    /// <summary>Last unlock takes the Leaderboard box's column while that box isn't shown (Casual).</summary>
    public int LastUnlockSpan => Leaderboards.ShowBox ? 1 : 2;

    // the lower box: the setup strip under "Getting started" while no game runs, the next achievements after
    public string NextHeader => Game.HasGame ? "Next achievements" : "Getting started";
    public bool ShowNextEmpty => Game.HasGame && !Achievements.HasNext;
    /// <summary>The engine sends the list just before the Running status: the rows wait for the game, so they never
    /// draw over the setup strip for a frame.</summary>
    public bool ShowNextList => Game.HasGame && Achievements.HasNext;

    private void OnLowerBoxInputChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(GameViewModel.HasGame) or nameof(AchievementsViewModel.HasNext))
        {
            if (e.PropertyName == nameof(GameViewModel.HasGame))
                OnPropertyChanged(nameof(NextHeader));
            OnPropertyChanged(nameof(ShowNextEmpty));
            OnPropertyChanged(nameof(ShowNextList));
        }
    }

    [RelayCommand]
    private void ShowAchievements() => _showPage(Pages.Achievements);

    // last unlock
    [ObservableProperty] private bool _hasLastUnlock;
    [ObservableProperty] private string _lastUnlockTitle = "";
    [ObservableProperty] private string _lastUnlockDescription = "";
    [ObservableProperty] private string _lastUnlockPoints = "";
    [ObservableProperty] private string _lastUnlockStatus = "";
    [ObservableProperty] private string _lastUnlockMeta = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastUnlockPending))]
    private bool _lastUnlockFailed;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastUnlockPending))]
    private bool _lastUnlockAccepted;
    public bool LastUnlockPending => !LastUnlockFailed && !LastUnlockAccepted;
    [ObservableProperty] private Bitmap? _lastUnlockBadge;
    /// <summary>The unlocks before the last one this session, newest first (a few), each with its answer.</summary>
    public RowCollection<SessionUnlockViewModel> EarlierUnlocks { get; } = [];
    [ObservableProperty] private bool _hasEarlierUnlocks;

    // progress indicator, challenge indicators. The box keeps the achievement whose progress moved last until it unlocks,
    // its progress falls back to 0 or the game ends: rc_client hides its indicator 2 s after each step (a popup for
    // emulators), which emptied the box in the middle of a level (seen on hardware 2026-12-04)
    [ObservableProperty] private bool _hasProgressIndicator;
    private uint _progressId;
    [ObservableProperty] private string _progressIndicatorTitle = "";
    /// <summary>The achievement's page on RetroAchievements; the badge and the title link to it.</summary>
    [ObservableProperty] private Uri? _progressIndicatorPageUrl;
    [ObservableProperty] private string _progressIndicatorText = "";
    [ObservableProperty] private double _progressIndicatorPercent;
    /// <summary>When the progress last moved ("Updated 5:52 PM"): the box keeps it after rc_client's 2 s.</summary>
    [ObservableProperty] private string _progressIndicatorUpdated = "";
    [ObservableProperty] private Bitmap? _progressIndicatorBadge;
    public ObservableCollection<ChallengeViewModel> Challenges { get; } = [];
    [ObservableProperty] private bool _hasChallenges;
    [ObservableProperty] private bool _hasLiveProgress;

    // session (the footer)
    [ObservableProperty] private string _sessionText = "No session yet";
    /// <summary>Unlocks RetroAchievements hasn't answered yet: closing the companion now would lose them.</summary>
    [ObservableProperty] private int _unsentUnlocks;

    public void Apply(EngineStatus s)
    {
        if (s.Game != null)
            _sessionStart ??= DateTime.Now;
        UpdateSession();
    }

    public async Task OnNotificationAsync(RcEvent e)
    {
        switch (e.Type)
        {
            // a server notice ("Warning: Unknown Emulator") that rc_client "unlocks": no unlock, no sound, not counted
            // RA's text as its heading; under it what it means for DSPicoRA (Hardcore unlocks don't count yet) and the way
            // out, while Hardcore is still on. It stays until clicked: the session earns nothing meanwhile
            case RcEventType.AchievementTriggered when e.IsWarning:
                var badge = await _badges.GetAsync(e.BadgeUrl);
                _notifier.Toast(_mode.HardcoreActive
                    ? new ToastModel(ToastKind.Notice, "Notice from RetroAchievements", e.Title ?? "",
                        "DSPicoRA isn't approved for Hardcore yet, so Hardcore unlocks won't count.", badge, Sticky: true,
                        ActionText: "Switch to Casual", Action: _mode.SwitchToCasual)
                    : new ToastModel(ToastKind.Notice, "Notice from RetroAchievements", e.Title ?? "", e.Description, badge));
                break;
            case RcEventType.AchievementTriggered:
                _notifier.Play(e.Type);
                await OnUnlock(e);
                break;
            case RcEventType.GameCompleted:
                _notifier.Play(e.Type);
                _notifier.Toast(new ToastModel(ToastKind.Unlock, "Set complete", Game.Title,
                    "Every achievement of this game is unlocked.", Game.Badge));
                break;
            // a subset of the game (rc_client raises GameCompleted for the core set only): its own title and badge
            case RcEventType.SubsetCompleted:
                _notifier.Play(e.Type);
                var setBadge = await _badges.GetAsync(e.BadgeUrl);
                _notifier.Toast(new ToastModel(ToastKind.Unlock, "Subset complete", e.Title ?? "",
                    "Every achievement of this subset is unlocked.", setBadge ?? Game.Badge));
                break;

            case RcEventType.ProgressIndicatorShow:
            case RcEventType.ProgressIndicatorUpdate:
                bool other = e.Id != _progressId || !HasProgressIndicator;
                _progressId = e.Id;
                HasProgressIndicator = true;
                ProgressIndicatorTitle = e.Title ?? "";
                ProgressIndicatorPageUrl = RaSite.AchievementPage(_settings.Host, e.Id);
                ShowProgress(e.Text ?? "", e.MeasuredPercent);
                // before the badge loads: "Nothing in progress right now." must not stay up beside the progress meanwhile
                UpdateLiveProgress();
                if (other || ProgressIndicatorBadge == null)
                {
                    var progressBadge = await _badges.GetAsync(e.BadgeUrl);
                    if (_progressId == e.Id && HasProgressIndicator)
                        ProgressIndicatorBadge = progressBadge;
                }
                break;
            // rc_client's 2 s are up: the box keeps the progress (OnAchievementProgress clears it when it ends)
            case RcEventType.ProgressIndicatorHide:
                break;

            case RcEventType.ChallengeIndicatorShow:
                if (Challenges.All(c => c.Id != e.Id))
                {
                    var c = new ChallengeViewModel(e.Id, e.Title ?? "", _settings.Host);
                    Challenges.Add(c);
                    UpdateLiveProgress(); // before the badge loads, as with the progress
                    c.Badge = await _badges.GetAsync(e.BadgeUrl);
                }
                break;
            case RcEventType.ChallengeIndicatorHide:
                foreach (var c in Challenges.Where(c => c.Id == e.Id).ToList())
                    Challenges.Remove(c);
                UpdateLiveProgress();
                break;

            case RcEventType.ServerError when e.Id != 0:
                Answer(e.Id, SubmitState.Rejected, e.Text);
                break;
            // rc_client keeps the unlocks and sends them when the server is back
            case RcEventType.Disconnected:
                _offline = true;
                foreach (var u in _unlocks.Where(u => u.State == SubmitState.Sending).ToList())
                    Answer(u.Id, SubmitState.Waiting, null);
                break;
            case RcEventType.Reconnected:
                _offline = false;
                foreach (var u in _unlocks.Where(u => u.State == SubmitState.Waiting).ToList())
                    Answer(u.Id, SubmitState.Sending, null);
                break;
            case RcEventType.Reset:
                Challenges.Clear();
                ClearProgress();
                break;
        }
    }

    /// <summary>The server's answer to an unlock (from the award request's response).</summary>
    public void OnAward(uint id, bool ok, string? error) =>
        Answer(id, ok ? SubmitState.Accepted : SubmitState.Rejected, ok ? null : error);

    /// <summary>
    /// Where one unlock of this session stands now: its row, the Last unlock box (if it is the last), the earlier
    /// unlocks, the session line and its toast all follow. Only an accepted unlock counts toward the session.
    /// </summary>
    private void Answer(uint id, SubmitState state, string? reason)
    {
        var u = _unlocks.LastOrDefault(u => u.Id == id);
        if (u == null || u.State is SubmitState.Accepted or SubmitState.Rejected)
            return;
        u.State = state;
        u.Reason = reason;
        Achievements.SetSubmit(id, state, reason);
        if (id == _lastUnlockId)
            ShowLastUnlockState(u);
        UpdateSession();
        // before its popup is up (the badge still loading), the popup starts in this state anyway
        if (_unlockBadges.TryGetValue(id, out var badge))
            _notifier.Update(UnlockToast(u, badge));
    }

    /// <summary>The badges of this session's unlocks; an unlock is in here once its popup is up.</summary>
    private readonly Dictionary<uint, Bitmap?> _unlockBadges = [];

    private void ShowLastUnlockState(SessionUnlockViewModel u)
    {
        LastUnlockAccepted = u.IsAccepted;
        LastUnlockFailed = u.IsRejected;
        LastUnlockStatus = u.StatusText;
    }

    /// <summary>
    /// The popup of an unlock: "Earned" while it is on its way, "Unlocked" once RetroAchievements has taken it, and a
    /// red one that stays until clicked if it refused it. The same unlock's popup is updated in place while it is open.
    /// </summary>
    private static ToastModel UnlockToast(SessionUnlockViewModel u, Bitmap? badge) => u.State switch
    {
        SubmitState.Accepted => new ToastModel(ToastKind.Unlock, $"Unlocked · {u.PointsText} · {u.ModeName}", u.Title,
            u.Description, badge, u.Id),
        SubmitState.Rejected => new ToastModel(ToastKind.UnlockRejected, "Not accepted by RetroAchievements", u.Title,
            string.IsNullOrWhiteSpace(u.Reason) ? "It doesn't count toward your profile." : u.Reason, badge, u.Id, Sticky: true),
        SubmitState.Waiting => new ToastModel(ToastKind.Unlock, "Earned · waiting for RetroAchievements", u.Title,
            u.Description, badge, u.Id),
        _ => new ToastModel(ToastKind.Unlock, "Earned · sending to RetroAchievements", u.Title, u.Description, badge, u.Id),
    };

    private async Task OnUnlock(RcEvent e)
    {
        // state first: the server's answer can arrive while the badge is still loading
        var u = new SessionUnlockViewModel(e.Id, e.Title ?? "", e.Description ?? "", e.Points, _mode.ModeName, DateTime.Now,
            _offline ? SubmitState.Waiting : SubmitState.Sending);
        if (HasLastUnlock && _unlocks.Count > 0)
            ShowEarlier();
        _unlocks.Add(u);
        _lastUnlockId = e.Id;
        _sessionStart ??= DateTime.Now;
        Achievements.SetSubmit(e.Id, u.State, null);
        HasLastUnlock = true;
        LastUnlockTitle = u.Title;
        LastUnlockDescription = u.Description;
        LastUnlockPoints = u.PointsText;
        LastUnlockMeta = $"{u.TimeText} · {LastUnlockPoints}";
        ShowLastUnlockState(u);
        LastUnlockBadge = null;
        UpdateSession();
        var badge = await _badges.GetAsync(e.BadgeUrl);
        if (_lastUnlockId == e.Id)
            LastUnlockBadge = badge;
        if (HasProgressIndicator && _progressId == e.Id)
            ClearProgress();
        LastUnlockArrived?.Invoke();
        // the answer may already be in while the badge loaded: the popup starts in the unlock's current state
        _unlockBadges[e.Id] = badge;
        _notifier.Toast(UnlockToast(u, badge));
    }

    /// <summary>The unlocks before the last one, newest first, so each keeps showing its answer.</summary>
    private void ShowEarlier()
    {
        EarlierUnlocks.ReplaceAll(_unlocks.AsEnumerable().Reverse().Take(EarlierShown).ToList());
        HasEarlierUnlocks = EarlierUnlocks.Count > 0;
    }

    /// <summary>
    /// The achievement list, fresh (a new set, an unlock, a mode switch) or with new Measured progress (once a second
    /// while it moves): the box follows its achievement and ends when that one unlocks, falls back to 0 (a ResetIf, a
    /// lost run) or isn't in the list any more (another game, no game).
    /// </summary>
    public void OnAchievementProgress(IReadOnlyList<RcAchievement> list)
    {
        if (!HasProgressIndicator)
            return;
        var a = list.FirstOrDefault(a => a.Id == _progressId);
        if (a == null || a.IsUnlocked || a.MeasuredPercent <= 0)
            ClearProgress();
        else if (a.MeasuredProgress != ProgressIndicatorText)
            ShowProgress(a.MeasuredProgress, a.MeasuredPercent);
    }

    private void ShowProgress(string text, double percent)
    {
        ProgressIndicatorText = text;
        ProgressIndicatorPercent = percent;
        // the box is narrow in a small window: the line wraps after "Updated", never inside the time
        ProgressIndicatorUpdated = $"Updated {Wording.Time(DateTime.Now).Replace(' ', ' ')}";
    }

    private void ClearProgress()
    {
        HasProgressIndicator = false;
        _progressId = 0;
        ProgressIndicatorBadge = null;
        ProgressIndicatorPageUrl = null;
        UpdateLiveProgress();
    }

    private void UpdateLiveProgress()
    {
        HasChallenges = Challenges.Count > 0;
        HasLiveProgress = HasProgressIndicator || HasChallenges;
    }

    /// <summary>The footer counts what RetroAchievements accepted; unlocks still on their way are named apart.</summary>
    private void UpdateSession()
    {
        UnsentUnlocks = _unlocks.Count(u => u.IsPending);
        if (_sessionStart is not { } start)
        {
            SessionText = "No session yet";
            return;
        }
        var accepted = _unlocks.Where(u => u.IsAccepted).ToList();
        int pending = _unlocks.Count(u => u.IsPending);
        // points by the mode they were earned in, as RA keeps them apart ("1 Casual point"); both after a mode change
        var points = accepted.GroupBy(u => u.ModeName).OrderBy(m => m.Key == "Casual")
            .Select(m => Wording.Plural((uint)m.Sum(u => u.Points), m.Key == "Casual" ? "Casual point" : "hardcore point"))
            .DefaultIfEmpty(Wording.Plural(0, _mode.HardcoreActive ? "hardcore point" : "Casual point"));
        SessionText = $"Session since {Wording.Time(start)} · {string.Join(", ", points)} · " +
                      Wording.Plural((uint)accepted.Count, "unlock") +
                      (pending > 0 ? $" · {pending} waiting for RetroAchievements" : "");
    }
}
