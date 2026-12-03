using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.Features.Achievements;

/// <summary>One sort order of the achievement list. <see cref="Key"/> is the RA site's own key (the ?sort= value).</summary>
public sealed record AchievementSortOrder(string Key, string Label);

/// <summary>
/// The achievement list's sort orders, as the game page on retroachievements.org offers them: the same labels, menu
/// order and comparisons (RAWeb resources/js/common/utils/sortAchievements.ts and GameAchievementSetToolbar.tsx).
/// "Won by" uses the server's rarity: unlocks divided by the same player count, so it orders like the unlock counts.
/// </summary>
public static class AchievementSort
{
    public const string UnlockedFirst = "normal";

    public static IReadOnlyList<AchievementSortOrder> Orders { get; } =
    [
        new("normal", "Unlocked first"),
        new("displayOrder", "Display order (first)"),
        new("-displayOrder", "Display order (last)"),
        new("wonBy", "Won by (most)"),
        new("-wonBy", "Won by (least)"),
        new("points", "Points (most)"),
        new("-points", "Points (least)"),
        new("title", "Title (A - Z)"),
        new("-title", "Title (Z - A)"),
        new("type", "Type (asc)"),
        new("-type", "Type (desc)"),
    ];

    public static int IndexOf(string? key)
    {
        for (int i = 0; i < Orders.Count; i++)
            if (Orders[i].Key == key)
                return i;
        return 0;
    }

    /// <summary>Sorts <paramref name="list"/> by <paramref name="key"/>; an unknown key sorts as "Unlocked first".</summary>
    public static List<T> Sort<T>(IEnumerable<T> list, string? key, Func<T, RcAchievement> of)
    {
        var sorted = list.ToList();
        // List.Sort isn't stable; the RA site's sort is. Every comparison ends on the display order, then the id.
        sorted.Sort((x, y) => Compare(of(x), of(y), key));
        return sorted;
    }

    private static int Compare(RcAchievement a, RcAchievement b, string? key)
    {
        int c;
        switch (key)
        {
            case "displayOrder":
            case "-displayOrder":
                return Display(a, b) * (key == "displayOrder" ? 1 : -1);

            case "points":
            case "-points":
            {
                int m = key == "points" ? 1 : -1;
                // most points first; on a tie the later display position first (as on the site)
                c = b.Points.CompareTo(a.Points);
                return c != 0 ? c * m : Display(b, a) * m;
            }

            case "title":
            case "-title":
                c = string.Compare(a.Title, b.Title, StringComparison.InvariantCultureIgnoreCase);
                return c != 0 ? c * (key == "title" ? 1 : -1) : Display(a, b);

            case "type":
            case "-type":
            {
                int m = key == "type" ? 1 : -1;
                c = TypeRank(a.Type).CompareTo(TypeRank(b.Type));
                return c != 0 ? c * m : Display(a, b) * m;
            }

            case "wonBy":
            case "-wonBy":
            {
                // most unlocked first: hardcore unlocks, then all unlocks, then display order (all in one direction)
                int m = key == "wonBy" ? -1 : 1;
                c = a.RarityHardcore.CompareTo(b.RarityHardcore);
                if (c == 0)
                    c = a.Rarity.CompareTo(b.Rarity);
                return c != 0 ? c * m : Display(a, b) * m;
            }

            default: // "normal": unlocked first, each group in display order
                c = b.IsUnlocked.CompareTo(a.IsUnlocked);
                return c != 0 ? c : Display(a, b);
        }
    }

    private static int Display(RcAchievement a, RcAchievement b)
    {
        int c = a.DisplayOrder.CompareTo(b.DisplayOrder);
        return c != 0 ? c : a.Id.CompareTo(b.Id);
    }

    /// <summary>The site's type order: progression, win condition, missable, then achievements without a type.</summary>
    private static int TypeRank(uint type) => type switch
    {
        RcAchievement.TypeProgression => 0,
        RcAchievement.TypeWin => 1,
        RcAchievement.TypeMissable => 2,
        _ => 3,
    };
}
