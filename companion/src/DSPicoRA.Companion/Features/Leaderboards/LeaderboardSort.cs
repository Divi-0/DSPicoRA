using DSPicoRA.Companion.Features.Achievements;
using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.Features.Leaderboards;

/// <summary>
/// The leaderboard list's sort orders, as the game page on retroachievements.org offers them in its leaderboards view:
/// the same keys, labels, menu order and comparisons (RAWeb resources/js/common/utils/sortLeaderboards.ts, the
/// leaderboards branch of GameAchievementSetToolbar.tsx, labels from PlayableListSortButton.tsx). The "My Rank" orders
/// need a logged-in user, which the companion always has while a game runs.
/// </summary>
public static class LeaderboardSort
{
    public const string DisplayOrder = "displayOrder";

    public static IReadOnlyList<AchievementSortOrder> Orders { get; } =
    [
        new("displayOrder", "Display order (first)"),
        new("-displayOrder", "Display order (last)"),
        new("title", "Title (A - Z)"),
        new("-title", "Title (Z - A)"),
        new("rank", "My Rank (best)"),
        new("-rank", "My Rank (worst)"),
    ];

    public static int IndexOf(string? key)
    {
        for (int i = 0; i < Orders.Count; i++)
            if (Orders[i].Key == key)
                return i;
        return 0;
    }

    /// <summary>
    /// Sorts <paramref name="list"/> (in the set's order, as rc_client lists it) by <paramref name="key"/>;
    /// <paramref name="rank"/> gives the user's rank on a leaderboard, 0 for none. An unknown key keeps the set's order,
    /// as the site's default branch does.
    /// </summary>
    public static List<T> Sort<T>(IEnumerable<T> list, string? key, Func<T, RcLeaderboard> of, Func<T, uint> rank)
    {
        var items = list.ToList();
        switch (key)
        {
            case "displayOrder":
            case "-displayOrder":
            {
                int m = key == "displayOrder" ? 1 : -1;
                return Stable(items, (a, b) =>
                {
                    int c = of(a).DisplayOrder.CompareTo(of(b).DisplayOrder);
                    return (c != 0 ? c : of(a).Id.CompareTo(of(b).Id)) * m;
                });
            }

            case "title":
            case "-title":
            {
                int m = key == "title" ? 1 : -1;
                return Stable(items,
                    (a, b) => string.Compare(of(a).Title, of(b).Title, StringComparison.InvariantCultureIgnoreCase) * m);
            }

            case "rank":
            case "-rank":
            {
                // the site: no rank sorts last for "best" (MAX_SAFE_INTEGER) and as 0 for "worst", which it then reverses,
                // so unranked boards end up last both ways and ties come out reversed for "worst"
                bool best = key == "rank";
                ulong R(T x) => rank(x) is var r and > 0 ? r : best ? ulong.MaxValue : 0;
                var sorted = Stable(items, (a, b) => R(a).CompareTo(R(b)));
                if (!best)
                    sorted.Reverse();
                return sorted;
            }

            default:
                return items;
        }
    }

    /// <summary>Array.prototype.sort is stable; List.Sort isn't. Ties keep their input order.</summary>
    private static List<T> Stable<T>(List<T> items, Comparison<T> compare) =>
        items.Select((x, i) => (x, i))
            .OrderBy(p => p, Comparer<(T x, int i)>.Create((p, q) =>
            {
                int c = compare(p.x, q.x);
                return c != 0 ? c : p.i.CompareTo(q.i);
            }))
            .Select(p => p.x)
            .ToList();
}
