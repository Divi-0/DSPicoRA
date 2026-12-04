using System.Globalization;

namespace DSPicoRA.Companion.Shared;

/// <summary>Small wording helpers the features' texts share.</summary>
public static class Wording
{
    /// <summary>"1 point", "2 points".</summary>
    public static string Plural(uint n, string word) => n == 1 ? $"1 {word}" : $"{n} {word}s";

    // Dates and times in the RA site's format (dayjs 'lll', "Dec 3, 2026 8:50 PM"), the same everywhere in the window.
    // Invariant: the UI is English whatever the system locale.

    /// <summary>A date with its time: "Dec 3, 2026 8:50 PM", in local time.</summary>
    public static string Date(DateTimeOffset t) =>
        t.ToLocalTime().ToString("MMM d, yyyy h:mm tt", CultureInfo.InvariantCulture);

    /// <summary>A time of today: "8:50 PM".</summary>
    public static string Time(DateTime t) => t.ToString("h:mm tt", CultureInfo.InvariantCulture);

    /// <summary>A time of today to the second, for tooltips: "8:50:12 PM".</summary>
    public static string TimeWithSeconds(DateTime t) => t.ToString("h:mm:ss tt", CultureInfo.InvariantCulture);
}
