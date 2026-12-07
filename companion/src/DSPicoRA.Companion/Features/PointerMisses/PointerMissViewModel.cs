using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DSPicoRA.Companion.Shared.Mvvm;

namespace DSPicoRA.Companion.Features.PointerMisses;

/// <summary>
/// The in-window warning after rcheevos kept reading memory the DS didn't send (<see cref="PointerMissReport"/>): some
/// achievements of the game may not unlock. It asks for a report on GitHub, says how, and shows the details to copy into
/// it, where in the game first. The engine raises it once per game start.
/// </summary>
public partial class PointerMissViewModel : ViewModelBase
{
    /// <summary>Where reports go: the project's issues on GitHub.</summary>
    public const string IssuesUrl = "https://github.com/Divi-0/DSPicoRA/issues";
    /// <summary>The issues page for the warning's link.</summary>
    public static readonly Uri IssuesPage = new(IssuesUrl);
    /// <summary>The link's text: the address without its scheme.</summary>
    public const string IssuesLinkText = "github.com/Divi-0/DSPicoRA/issues";

    public const string DialogTitle = "Some achievements may not unlock in this game";
    public const string Intro =
        "While you played, the achievements read game memory the DS didn't send. DSPicoRA most likely doesn't follow " +
        "one of this game's pointers yet. Please report it on GitHub so it can be fixed for this game.";
    public const string Footnote = "Your achievements keep running. This warning shows once per game start.";

    [ObservableProperty] private bool _showDialog;
    [ObservableProperty] private string _details = "";

    /// <summary>Opens the warning with <paramref name="report"/>'s details.</summary>
    public void Show(PointerMissReport report)
    {
        Details = DetailsOf(report);
        ShowDialog = true;
    }

    [RelayCommand]
    private void Close() => ShowDialog = false;

    /// <summary>The details as they go into the issue: one "Label: value" line each, where in the game first.</summary>
    public static string DetailsOf(PointerMissReport r)
    {
        var reads = string.Join(", ", r.Reads.Take(PointerMissReport.ListedReads).Select(m => $"0x{m.Address:X7}:{m.Bytes}"));
        if (r.Reads.Count > PointerMissReport.ListedReads)
            reads += $" and {r.Reads.Count - PointerMissReport.ListedReads} more";
        return string.Join("\n",
            "Where in the game: " + (string.IsNullOrWhiteSpace(r.RichPresence)
                ? "(this set has no rich presence; please describe it)"
                : r.RichPresence.Trim()),
            $"When: {After(r.AfterLoad)} after the game loaded",
            $"Game: {r.Title} (RetroAchievements game {r.GameId})",
            $"ROM hash: {r.Hash}",
            $"Mode: {(r.Hardcore ? "Hardcore" : "Casual")}",
            $"Missed reads: {reads}",
            $"Versions: {r.Versions}");
    }

    /// <summary>"less than a minute", "12 min", "1 h 5 min".</summary>
    private static string After(TimeSpan t) => t.TotalMinutes switch
    {
        < 1 => "less than a minute",
        < 60 => $"{(int)t.TotalMinutes} min",
        _ => $"{(int)t.TotalHours} h {t.Minutes} min",
    };
}
