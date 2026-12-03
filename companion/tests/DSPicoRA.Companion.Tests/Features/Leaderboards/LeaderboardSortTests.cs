using DSPicoRA.Companion.Features.Leaderboards;
using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.Tests.Features.Leaderboards;

/// <summary>The leaderboard list's sort orders match the game page on retroachievements.org (sortLeaderboards.ts).</summary>
public class LeaderboardSortTests
{
    // in the set's order; the user's ranks per leaderboard id (0: no entry)
    private static readonly RcLeaderboard[] Set =
    [
        CreateLeaderboard(31, 0, "bravo"),
        CreateLeaderboard(32, 1, "Alpha"),
        CreateLeaderboard(33, 2, "charlie"),
        CreateLeaderboard(34, 3, "delta"),
    ];
    private static readonly Dictionary<uint, uint> Ranks = new() { [31] = 5, [32] = 0, [33] = 1, [34] = 5 };

    [Fact]
    public void GivenTheSortMenu_WhenListingItsOrders_ThenItIsTheSitesMenu()
    {
        // Arrange: nothing, the menu is fixed

        // Act
        var orders = LeaderboardSort.Orders;

        // Assert
        orders.Select(o => o.Key).ShouldBe(["displayOrder", "-displayOrder", "title", "-title", "rank", "-rank"]);
        orders[4].Label.ShouldBe("My Rank (best)");
    }

    [Theory]
    [InlineData("displayOrder", new uint[] { 31, 32, 33, 34 })]
    [InlineData("-displayOrder", new uint[] { 34, 33, 32, 31 })]
    public void GivenADisplayOrderKey_WhenSorting_ThenTheDisplayOrderComesOutInThatDirection(string key, uint[] expected)
    {
        // Arrange: the set (field)

        // Act
        var sorted = LeaderboardSort.Sort(Set, key, l => l, l => Ranks[l.Id]);

        // Assert
        sorted.Select(l => l.Id).ShouldBe(expected);
    }

    [Fact]
    public void GivenTitlesInMixedCase_WhenSortingByTitle_ThenCaseIsIgnored()
    {
        // Arrange: the set (field)

        // Act
        var sorted = LeaderboardSort.Sort(Set, "title", l => l, l => Ranks[l.Id]);

        // Assert
        sorted.Select(l => l.Id).ShouldBe([32u, 31, 33, 34]);
    }

    [Fact]
    public void GivenTiedRanksAndAnUnrankedBoard_WhenSortingByBestRank_ThenTiesKeepTheSetOrderAndUnrankedComesLast()
    {
        // Arrange: the set and ranks (fields)

        // Act
        var sorted = LeaderboardSort.Sort(Set, "rank", l => l, l => Ranks[l.Id]);

        // Assert
        sorted.Select(l => l.Id).ShouldBe([33u, 31, 34, 32]);
    }

    [Fact]
    public void GivenTiedRanksAndAnUnrankedBoard_WhenSortingByWorstRank_ThenItIsTheReversedAscendingSort()
    {
        // Arrange: the set and ranks (fields); the site sorts ascending with unranked as 0, then reverses: ties come
        // out reversed, unranked last

        // Act
        var sorted = LeaderboardSort.Sort(Set, "-rank", l => l, l => Ranks[l.Id]);

        // Assert
        sorted.Select(l => l.Id).ShouldBe([34u, 31, 33, 32]);
    }

    [Fact]
    public void GivenAnUnknownKey_WhenSorting_ThenTheSetOrderIsKept()
    {
        // Arrange: the set (field)

        // Act
        var sorted = LeaderboardSort.Sort(Set, "normal", l => l, l => Ranks[l.Id]);

        // Assert
        sorted.Select(l => l.Id).ShouldBe([31u, 32, 33, 34]);
    }

    private static RcLeaderboard CreateLeaderboard(uint id, uint displayOrder, string title) =>
        new(id, title, "", RcLeaderboard.StateActive, RcLeaderboard.FormatScore, false, displayOrder);
}
