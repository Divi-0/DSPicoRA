using DSPicoRA.Companion.Features.Achievements;
using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.Tests.Features.Achievements;

/// <summary>The achievement list's sort orders match the game page on retroachievements.org.</summary>
public class AchievementSortTests
{
    // as rcheevos lists them: locked first, unlocked last
    private static readonly RcAchievement[] Set =
    [
        CreateAchievement(11, 1, "bravo", 10, type: RcAchievement.TypeMissable, rarity: 40, rarityHardcore: 5),
        CreateAchievement(12, 2, "Delta", 25, type: RcAchievement.TypeWin, rarity: 10, rarityHardcore: 1),
        CreateAchievement(13, 3, "alpha", 10, rarity: 40, rarityHardcore: 5),
        CreateAchievement(10, 0, "Charlie", 5, unlocked: true, type: RcAchievement.TypeProgression, rarity: 90,
            rarityHardcore: 30),
        CreateAchievement(14, 4, "echo", 1, unlocked: true, rarity: 60, rarityHardcore: 5),
    ];

    [Fact]
    public void GivenTheDefaultKey_WhenSorting_ThenUnlockedComeFirstAndEachGroupKeepsTheDisplayOrder()
    {
        // Arrange: the set (field)

        // Act
        var sorted = AchievementSort.Sort(Set, "normal", a => a);

        // Assert
        sorted.Select(a => a.Id).ShouldBe([10u, 14, 11, 12, 13]);
    }

    [Fact]
    public void GivenAnUnknownKey_WhenSorting_ThenItSortsAsUnlockedFirst()
    {
        // Arrange: the set (field)

        // Act
        var sorted = AchievementSort.Sort(Set, "nonsense", a => a);

        // Assert
        sorted.Select(a => a.Id).ShouldBe([10u, 14, 11, 12, 13]);
    }

    [Theory]
    [InlineData("displayOrder", new uint[] { 10, 11, 12, 13, 14 })]
    [InlineData("-displayOrder", new uint[] { 14, 13, 12, 11, 10 })]
    public void GivenADisplayOrderKey_WhenSorting_ThenTheDisplayOrderComesOutInThatDirection(string key, uint[] expected)
    {
        // Arrange: the set (field)

        // Act
        var sorted = AchievementSort.Sort(Set, key, a => a);

        // Assert
        sorted.Select(a => a.Id).ShouldBe(expected);
    }

    [Theory]
    [InlineData("points", new uint[] { 12, 13, 11, 10, 14 })]
    [InlineData("-points", new uint[] { 14, 10, 11, 13, 12 })]
    public void GivenEqualPoints_WhenSortingByPoints_ThenTiesGoToTheLaterDisplayPositionAsOnTheSite(string key, uint[] expected)
    {
        // Arrange: the set (field), 11 and 13 both give 10 points

        // Act
        var sorted = AchievementSort.Sort(Set, key, a => a);

        // Assert
        sorted.Select(a => a.Id).ShouldBe(expected);
    }

    [Theory]
    [InlineData("title", new uint[] { 13, 11, 10, 12, 14 })]
    [InlineData("-title", new uint[] { 14, 12, 10, 11, 13 })]
    public void GivenTitlesInMixedCase_WhenSortingByTitle_ThenCaseIsIgnored(string key, uint[] expected)
    {
        // Arrange: the set (field)

        // Act
        var sorted = AchievementSort.Sort(Set, key, a => a);

        // Assert
        sorted.Select(a => a.Id).ShouldBe(expected);
    }

    [Theory]
    [InlineData("type", new uint[] { 10, 12, 11, 13, 14 })]
    [InlineData("-type", new uint[] { 14, 13, 11, 12, 10 })]
    public void GivenTypedAchievements_WhenSortingByType_ThenProgressionWinMissableAndUntypedFollowInThatOrder(string key,
        uint[] expected)
    {
        // Arrange: the set (field)

        // Act
        var sorted = AchievementSort.Sort(Set, key, a => a);

        // Assert
        sorted.Select(a => a.Id).ShouldBe(expected);
    }

    [Theory]
    [InlineData("wonBy", new uint[] { 10, 14, 13, 11, 12 })]
    [InlineData("-wonBy", new uint[] { 12, 11, 13, 14, 10 })]
    public void GivenRarities_WhenSortingByWonBy_ThenHardcoreUnlocksRankFirstThenAllUnlocks(string key, uint[] expected)
    {
        // Arrange: the set (field); 11 and 13 tie on both rarities, so the display order breaks the tie in the sort's
        // direction

        // Act
        var sorted = AchievementSort.Sort(Set, key, a => a);

        // Assert
        sorted.Select(a => a.Id).ShouldBe(expected);
    }

    [Fact]
    public void GivenTheSortMenu_WhenListingItsOrders_ThenTheyUseTheSitesLabelsInItsMenuOrder()
    {
        // Arrange: nothing, the menu is fixed

        // Act
        var labels = AchievementSort.Orders.Select(o => o.Label);

        // Assert
        labels.ShouldBe(
            ["Unlocked first", "Display order (first)", "Display order (last)", "Won by (most)", "Won by (least)",
             "Points (most)", "Points (least)", "Title (A - Z)", "Title (Z - A)", "Type (asc)", "Type (desc)"]);
    }

    [Theory]
    [InlineData(null, 0)] // nothing saved: the first entry
    [InlineData("wonBy", 3)]
    public void GivenASavedKey_WhenLookingUpItsMenuEntry_ThenItsPositionInTheMenuComesBack(string? key, int expected)
    {
        // Arrange: nothing, the menu is fixed

        // Act
        int index = AchievementSort.IndexOf(key);

        // Assert
        index.ShouldBe(expected);
    }

    private static RcAchievement CreateAchievement(uint id, uint displayOrder, string title, uint points,
        bool unlocked = false, uint type = RcAchievement.TypeStandard, float rarity = 50, float rarityHardcore = 10) =>
        new(id, title, "", points, unlocked ? RcAchievement.StateUnlocked : RcAchievement.StateActive, 3, 0,
            unlocked ? 1u : 0u, 0, "", null, null, displayOrder, type, rarity, rarityHardcore);
}
