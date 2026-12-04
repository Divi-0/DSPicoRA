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
    /// <summary>The counts of the mode in effect, named: "In Casual: 2 of 8 achievements · 11 of 121 points".</summary>
    [ObservableProperty] private string _summary = "";
    /// <summary>Complete in the mode in effect, 0-100: the big number.</summary>
    [ObservableProperty] private double _percent;
    [ObservableProperty] private string _percentText = "";
    /// <summary>RA's progress bar, 0-100: hardcore unlocks in gold from the left, then Casual-only unlocks in grey.</summary>
    [ObservableProperty] private double _barHardcore;
    /// <summary>Where the grey part ends: hardcore and Casual-only unlocks together.</summary>
    [ObservableProperty] private double _barAll;
    /// <summary>RA's tooltip on the bar: each mode's achievements and points.</summary>
    [ObservableProperty] private string _barTip = "";
    private bool _hardcore;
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
        _hardcore = s.HardcoreActive;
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
            BarHardcore = 0;
            BarAll = 0;
            BarTip = "";
            Badge = null;
            _shownGameId = 0;
        }
        RichPresence = string.IsNullOrWhiteSpace(s.RichPresence) ? null : s.RichPresence;
        RichPresenceStale = s.LinkLost;
    }

    /// <summary>
    /// The summary line, the percentage and the bar, from the loaded list (see <see cref="AchievementsViewModel.Counts"/>).
    /// The line and the percentage count what the mode in effect counts; the bar shows both modes, as RA's does.
    /// </summary>
    public void UpdateCounts()
    {
        if (_game == null)
            return;
        var c = _achievements.Counts(_hardcore);
        int unlocked = c.Unlocked(_hardcore);
        Summary = $"In {_mode.ModeName}: {unlocked} of {c.Total} achievements · " +
                  $"{c.PointsUnlocked(_hardcore)} of {Wording.Plural(c.PointsTotal, "point")}" +
                  (c.Unsupported > 0 ? $" · {c.Unsupported} not supported on the DS" : "");
        Percent = c.Total == 0 ? 0 : 100.0 * unlocked / c.Total;
        PercentText = $"{Percent:F0}%";
        BarHardcore = c.Total == 0 ? 0 : 100.0 * c.Hardcore / c.Total;
        BarAll = c.Total == 0 ? 0 : 100.0 * (c.Hardcore + c.CasualOnly) / c.Total;
        BarTip = ProgressTip(c);
    }

    /// <summary>RA's lines on its progress bar, one per mode that has unlocks.</summary>
    private static string ProgressTip(GameProgress c)
    {
        if (c.Hardcore == 0 && c.CasualOnly == 0)
            return $"0 of {c.Total} achievements unlocked";
        var lines = new List<string>();
        if (c.Hardcore > 0)
            lines.Add($"{c.Hardcore} of {c.Total} achievements unlocked in hardcore mode");
        if (c.CasualOnly > 0)
            lines.Add($"{c.CasualOnly} of {c.Total} achievements unlocked in Casual mode");
        if (c.Hardcore > 0)
            lines.Add($"{c.PointsHardcore} of {c.PointsTotal} points earned in hardcore mode");
        if (c.CasualOnly > 0)
            lines.Add($"{c.PointsCasualOnly} of {c.PointsTotal} points earned in Casual mode");
        return string.Join("\n", lines);
    }

    private async Task AnnounceAsync(RcGame g)
    {
        var badge = await _badges.GetAsync(g.BadgeUrl);
        if (g.Id != _shownGameId)
            return;
        Badge = badge;
        var c = _achievements.Counts(_hardcore);
        _notifier.Toast(new ToastModel(ToastKind.Game, $"Now playing · {_mode.ModeName} mode", g.Title,
            $"{c.Unlocked(_hardcore)} of {c.Total} achievements unlocked", badge));
    }
}
