using System.Globalization;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using DSPicoRA.Companion.Shared;
using DSPicoRA.Companion.Shared.Mvvm;
using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.Features.Achievements;

/// <summary>
/// One achievement set of the running game, as the RA game page shows it: a tab of the set selection (the set's badge,
/// its hover card) and, while selected, the set's header above the toolbar (title, subset tag, size, the player's
/// unlocks in each mode).
/// </summary>
public partial class AchievementSetViewModel : ViewModelBase
{
    /// <summary>RA's name for the core set, which has no title of its own (RAWeb's BASE_SET_LABEL).</summary>
    public const string BaseSetLabel = "Base Set";

    public RcSubset Source { get; }
    public uint Id { get; }
    public bool IsCore { get; }
    /// <summary>The set's title, "Base Set" for the core set.</summary>
    public string Title { get; }
    /// <summary>RA's subset tag before a subset's title ("Bonus Subset"); empty for the core set.</summary>
    public string TypeText { get; }
    public bool HasType => TypeText.Length > 0;
    /// <summary>The tab's name for screen readers and its tooltip: "Completionist, Bonus Subset".</summary>
    public string TabName => HasType ? $"{Title}, {TypeText}" : Title;

    [ObservableProperty] private Bitmap? _badge;
    [ObservableProperty] private bool _isSelected;

    /// <summary>"46 achievements worth 400 points", or that the set has none yet.</summary>
    [ObservableProperty] private string _sizeText = "";
    /// <summary>The hover card's lines: "46" and "400".</summary>
    [ObservableProperty] private string _achievementsText = "";
    [ObservableProperty] private string _pointsText = "";
    /// <summary>RA's progress lines under the size: hardcore unlocks, then unlocks in Casual only; empty for none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHardcoreText))]
    private string _hardcoreText = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCasualText))]
    private string _casualText = "";
    public bool HasHardcoreText => HardcoreText.Length > 0;
    public bool HasCasualText => CasualText.Length > 0;

    /// <summary>The set's unlocked and total counts for the page header: "5 of 46 unlocked".</summary>
    public int Total { get; private set; }
    public int Unlocked { get; private set; }

    public AchievementSetViewModel(RcSubset set, IBadgeCache badges)
    {
        Source = set;
        Id = set.Id;
        IsCore = set.IsCore;
        Title = set.IsCore || string.IsNullOrWhiteSpace(set.Title) ? BaseSetLabel : set.Title;
        TypeText = set.Type switch
        {
            RcSubset.TypeCore => "",
            RcSubset.TypeBonus => "Bonus Subset",
            RcSubset.TypeSpecialty => "Specialty Subset",
            RcSubset.TypeExclusive => "Exclusive Subset",
            _ => "Subset",
        };
        _ = LoadBadge(badges, set.BadgeUrl);
    }

    /// <summary>The set's lines from its rows. As everywhere else, an unlock counts once RetroAchievements has it.</summary>
    public void Update(IReadOnlyCollection<AchievementViewModel> rows)
    {
        uint points = (uint)rows.Sum(a => a.Points);
        Total = rows.Count;
        Unlocked = rows.Count(a => a.IsUnlocked && a.IsOnProfile);
        AchievementsText = Count(rows.Count);
        PointsText = Count(points);
        SizeText = rows.Count == 0 ? "There are no achievements for this set yet."
            : $"{Count(rows.Count)} {(rows.Count == 1 ? "achievement" : "achievements")} worth {Points(points)}";

        var hardcore = rows.Where(a => a.IsUnlockedHardcore && a.IsOnProfile).ToList();
        var casual = rows.Where(a => a.IsUnlockedCasualOnly && a.IsOnProfile).ToList();
        HardcoreText = hardcore.Count == 0 ? ""
            : $"Unlocked {Achievements(hardcore.Count)} worth {Points((uint)hardcore.Sum(a => a.Points))}";
        CasualText = casual.Count == 0 ? ""
            : $"Unlocked {Achievements(casual.Count)} worth {Points((uint)casual.Sum(a => a.Points), "Casual ")}";
    }

    private static string Achievements(int n) => n == 1 ? "1 achievement" : $"{Count(n)} achievements";

    private static string Points(uint n, string kind = "") => n == 1 ? $"1 {kind}point" : $"{Count(n)} {kind}points";

    private static string Count(long n) => n.ToString("N0", CultureInfo.InvariantCulture);

    private async Task LoadBadge(IBadgeCache badges, string? url) => Badge = await badges.GetAsync(url);
}
