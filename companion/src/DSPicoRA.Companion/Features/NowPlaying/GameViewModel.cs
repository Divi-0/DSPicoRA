using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using DSPicoRA.Companion.Features.Achievements;
using DSPicoRA.Companion.Features.Engine;
using DSPicoRA.Companion.Features.Mode;
using DSPicoRA.Companion.Features.Notifications;
using DSPicoRA.Companion.Shared;
using DSPicoRA.Companion.Shared.Mvvm;
using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.Features.NowPlaying;

/// <summary>The running game: the header on Now playing, the sidebar's first item, the "Now playing" popup.</summary>
public partial class GameViewModel : ViewModelBase
{
    private readonly AchievementsViewModel _achievements;
    private readonly ModeViewModel _mode;
    private readonly Notifier _notifier;
    private readonly IBadgeCache _badges;
    private RcGame? _game;
    private uint _shownGameId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NowPlayingLabel))]
    private bool _hasGame;
    /// <summary>The first sidebar item: the running game's title, "No game" while there is none.</summary>
    public string NowPlayingLabel => HasGame && Title.Length > 0 ? Title : "No game";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NowPlayingLabel))]
    private string _title = "";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private double _percent;
    [ObservableProperty] private string _percentText = "";
    [ObservableProperty] private Bitmap? _badge;
    [ObservableProperty] private string? _richPresence;
    /// <summary>The DS stopped sending: the Rich Presence is the last one it reported, shown muted.</summary>
    [ObservableProperty] private bool _richPresenceStale;

    public GameViewModel(AchievementsViewModel achievements, ModeViewModel mode, Notifier notifier, IBadgeCache badges)
    {
        _achievements = achievements;
        _mode = mode;
        _notifier = notifier;
        _badges = badges;
    }

    public void Apply(EngineStatus s)
    {
        var g = s.Game;
        _game = g;
        HasGame = g != null;
        if (g != null)
        {
            Title = g.Title;
            UpdateCounts();
            if (g.Id != _shownGameId)
            {
                _shownGameId = g.Id;
                _ = AnnounceAsync(g);
            }
        }
        else
        {
            Title = "";
            Summary = "";
            Percent = 0;
            Badge = null;
            _shownGameId = 0;
        }
        RichPresence = string.IsNullOrWhiteSpace(s.RichPresence) ? null : s.RichPresence;
        RichPresenceStale = s.LinkLost;
    }

    /// <summary>The summary line and the percentage, from the loaded list (see <see cref="AchievementsViewModel.Counts"/>).</summary>
    public void UpdateCounts()
    {
        if (_game == null)
            return;
        var c = _achievements.Counts();
        Summary = $"{c.Unlocked} of {c.Total} achievements · {c.PointsUnlocked} of {Wording.Plural(c.PointsTotal, "point")}" +
                  (c.Unsupported > 0 ? $" · {c.Unsupported} not supported on the DS" : "");
        Percent = c.Total == 0 ? 0 : 100.0 * c.Unlocked / c.Total;
        PercentText = $"{Percent:F0}%";
    }

    private async Task AnnounceAsync(RcGame g)
    {
        var badge = await _badges.GetAsync(g.BadgeUrl);
        if (g.Id != _shownGameId)
            return;
        Badge = badge;
        var c = _achievements.Counts();
        _notifier.Toast(new ToastModel(ToastKind.Game, $"Now playing · {_mode.ModeName} mode", g.Title,
            $"{c.Unlocked} of {c.Total} achievements unlocked", badge));
    }
}
