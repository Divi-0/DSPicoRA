using System.Globalization;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using DSPicoRA.Companion.Shared;
using DSPicoRA.Companion.Shared.Mvvm;
using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.Features.Achievements;

public partial class AchievementViewModel : ViewModelBase
{
    /// <summary>The rcheevos data this row shows; the list's sort orders read it.</summary>
    public RcAchievement Source { get; }
    public uint Id { get; }
    /// <summary>The achievement set it belongs to.</summary>
    public uint SubsetId { get; }
    /// <summary>The subset's title on rows outside the Achievements page (Next achievements), where nothing else says
    /// which set an achievement is from; empty for the core set.</summary>
    public string SetTag { get; }
    public bool HasSetTag => SetTag.Length > 0;
    public string Title { get; }
    /// <summary>The achievement's page on RetroAchievements; the title links to it.</summary>
    public Uri PageUrl { get; }
    public string Description { get; }
    public uint Points { get; }
    public string PointsText { get; }
    /// <summary>The site's points after the title: "(10)".</summary>
    public string PointsParen => $"({Points})";
    public string PointsTip => $"{Points} {PointsText}";
    public bool IsUnlocked { get; }
    /// <summary>Unlocked in hardcore: the gold part of the game's progress bar, as on RA.</summary>
    public bool IsUnlockedHardcore { get; }
    /// <summary>Unlocked in Casual only: the grey part of the bar. Shown in Hardcore too, where it doesn't count.</summary>
    public bool IsUnlockedCasualOnly { get; }
    public bool IsUnsupported { get; }
    /// <summary>The RA type tag after the title ("Missable", "Progression", "Win condition"); empty for none.</summary>
    public string TypeText { get; }
    public bool HasType => TypeText.Length > 0;
    public bool IsMissable { get; }
    /// <summary>RA's date line under the description, "Unlocked Dec 2, 2026 4:40 PM" in local time; empty while locked.</summary>
    public string UnlockedText { get; }
    public bool HasUnlockedText => UnlockedText.Length > 0;
    // The server's patch-data rates count one unlock too many ((unlocks + 1) / players, see UnlockCounts), so they are
    // only a stand-in until SetCounts brings the counts; the site's rate is unlocks / players, and so is ours then.
    /// <summary>Share of the game's players who have it, any mode, 0-100: the whole unlock-rate bar.</summary>
    [ObservableProperty] private double _rarity;
    /// <summary>Share who have it in hardcore, 0-100: the gold part of the bar, drawn from the left as on RA.</summary>
    [ObservableProperty] private double _rarityHardcore;
    /// <summary>RA's unlock rate with two decimals ("41.20%").</summary>
    [ObservableProperty] private string _rarityText;

    // RA's count line, "1,467 (1,063) of 1,483": all unlocks, hardcore unlocks in bold, the game's players
    [ObservableProperty] private bool _hasCounts;
    [ObservableProperty] private string _totalText = "";
    [ObservableProperty] private string _hardcoreText = "";
    [ObservableProperty] private string _playersText = "";
    /// <summary>RA sets the total in bold too when every unlock is hardcore.</summary>
    [ObservableProperty] private FontWeight _totalWeight = FontWeight.Normal;
    [ObservableProperty] private string _rarityTip;

    [ObservableProperty] private double _progress;
    [ObservableProperty] private bool _hasProgress;
    [ObservableProperty] private string _progressText;
    [ObservableProperty] private Bitmap? _badge;

    /// <summary>An unlock of this session: whether RetroAchievements has taken it (None for older unlocks).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSubmit), nameof(IsSubmitPending), nameof(IsSubmitAccepted), nameof(IsSubmitRejected))]
    private SubmitState _submit;
    [ObservableProperty] private string _submitText = "";
    public bool HasSubmit => Submit != SubmitState.None;
    public bool IsSubmitPending => SubmitWording.IsPending(Submit);
    public bool IsSubmitAccepted => Submit == SubmitState.Accepted;
    public bool IsSubmitRejected => Submit == SubmitState.Rejected;
    /// <summary>An unlock RetroAchievements has (an older one, or one of this session it accepted): only these are counted.</summary>
    public bool IsOnProfile => !IsSubmitPending && !IsSubmitRejected;

    public void SetSubmit(SubmitState state, string? reason)
    {
        Submit = state;
        SubmitText = SubmitWording.Text(state, reason);
    }

    public AchievementViewModel(RcAchievement a, IBadgeCache badges, string? host, string setTag = "")
    {
        Source = a;
        Id = a.Id;
        SubsetId = a.SubsetId;
        SetTag = setTag;
        Title = a.Title;
        PageUrl = RaSite.AchievementPage(host, a.Id);
        Description = a.Description;
        Points = a.Points;
        PointsText = a.Points == 1 ? "point" : "points";
        IsUnlocked = a.IsUnlocked;
        IsUnlockedHardcore = a.IsUnlockedHardcore;
        IsUnlockedCasualOnly = a.IsUnlockedAnyMode && !a.IsUnlockedHardcore;
        IsUnsupported = a.State == RcAchievement.StateDisabled || a.Bucket == RcAchievement.BucketUnsupported;
        _progress = a.MeasuredPercent;
        _hasProgress = !IsUnlocked && !string.IsNullOrEmpty(a.MeasuredProgress);
        _progressText = a.MeasuredProgress;
        TypeText = a.Type switch
        {
            RcAchievement.TypeMissable => "Missable",
            RcAchievement.TypeProgression => "Progression",
            RcAchievement.TypeWin => "Win condition",
            _ => "",
        };
        IsMissable = a.Type == RcAchievement.TypeMissable;
        UnlockedText = !IsUnlocked ? ""
            : a.UnlockTime > 0 ? "Unlocked " + Wording.Date(DateTimeOffset.FromUnixTimeSeconds(a.UnlockTime))
            : "Unlocked";
        _rarity = Math.Clamp(a.Rarity, 0, 100);
        _rarityHardcore = Math.Clamp(a.RarityHardcore, 0, _rarity);
        _rarityText = Percent(_rarity);
        _rarityTip = $"{Percent(_rarity)} of this game's players have unlocked it, {Percent(_rarityHardcore)} in hardcore";
        _ = LoadBadge(badges, IsUnlocked ? a.BadgeUrl : a.BadgeLockedUrl ?? a.BadgeUrl);
    }

    /// <summary>Live Measured progress from a progress indicator event.</summary>
    public void UpdateProgress(double percent, string text)
    {
        if (IsUnlocked || string.IsNullOrEmpty(text))
            return;
        Progress = percent;
        ProgressText = text;
        HasProgress = true;
    }

    /// <summary>
    /// Measured progress from the refreshed list (once a second while a game runs). rcheevos leaves the text empty while
    /// nothing is measured yet or the value is back at 0, and the bar goes away then.
    /// </summary>
    public void SetProgress(double percent, string text)
    {
        if (IsUnlocked)
            return;
        Progress = percent;
        ProgressText = text;
        HasProgress = text.Length > 0;
    }

    /// <summary>The unlock counts once the game's player count is known (null: rates only).</summary>
    public void SetCounts(UnlockCount? c)
    {
        HasCounts = c != null;
        if (c is not { } n)
            return;
        TotalText = Count(n.Total);
        HardcoreText = $"({Count(n.Hardcore)})";
        PlayersText = Count(n.Players);
        TotalWeight = n.Total == n.Hardcore && n.Hardcore > 0 ? FontWeight.Bold : FontWeight.Normal;
        if (n.Players > 0)
        {
            Rarity = Math.Min(100, n.Total * 100.0 / n.Players);
            RarityHardcore = Math.Min(Rarity, n.Hardcore * 100.0 / n.Players);
            RarityText = Percent(Rarity);
        }
        RarityTip = $"{Count(n.Total)} players have unlocked it, {Count(n.Hardcore)} of them in hardcore, " +
                    $"out of {Count(n.Players)} who played this game";
    }

    private static string Count(uint n) => n.ToString("N0", CultureInfo.InvariantCulture);

    private async Task LoadBadge(IBadgeCache badges, string? url) => Badge = await badges.GetAsync(url);

    // invariant: the UI is English whatever the system locale. Two decimals, as on the RA site.
    private static string Percent(double p) => string.Create(CultureInfo.InvariantCulture, $"{p:0.00}%");
}
