using DSPicoRA.Companion.Features.Achievements;
using DSPicoRA.Companion.Shared;
using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.Tests.Features.Achievements;

/// <summary>One achievement set's tab and header on the Achievements page, in the RA game page's names and words.</summary>
public class AchievementSetViewModelTests
{
    // the badges the tab and the rows would show (none load in a unit test)
    private readonly IBadgeCache _badges;

    public AchievementSetViewModelTests()
    {
        _badges = Substitute.For<IBadgeCache>();
    }

    [Theory]
    [InlineData(RcSubset.TypeCore, "", "Base Set", "", "Base Set")]
    [InlineData(RcSubset.TypeBonus, "Completionist", "Completionist", "Bonus Subset", "Completionist, Bonus Subset")]
    [InlineData(RcSubset.TypeSpecialty, "Nuzlocke", "Nuzlocke", "Specialty Subset", "Nuzlocke, Specialty Subset")]
    [InlineData(RcSubset.TypeExclusive, "Randomizer", "Randomizer", "Exclusive Subset", "Randomizer, Exclusive Subset")]
    public void GivenASetOfAType_WhenItsTabIsMade_ThenItCarriesRasNameAndTag(uint type, string serverTitle, string title,
        string tag, string tabName)
    {
        // Arrange
        var set = new RcSubset(7, 18690, serverTitle, type, null, 0, 0);

        // Act
        var tab = new AchievementSetViewModel(set, _badges);

        // Assert
        tab.Title.ShouldBe(title);
        tab.TypeText.ShouldBe(tag);
        tab.TabName.ShouldBe(tabName);
    }

    [Fact]
    public void GivenUnlocksInBothModes_WhenTheSetUpdates_ThenItsLinesCountEachModeApart()
    {
        // Arrange: 5 points in hardcore, 10 + 1 in Casual only, 25 locked
        var tab = new AchievementSetViewModel(new RcSubset(7, 18690, "Bonus Stage", RcSubset.TypeBonus, null, 4, 0), _badges);
        AchievementViewModel[] rows =
        [
            CreateRow(1, 5, RcAchievement.UnlockedSoftcore | RcAchievement.UnlockedHardcore),
            CreateRow(2, 10, RcAchievement.UnlockedSoftcore),
            CreateRow(3, 1, RcAchievement.UnlockedSoftcore),
            CreateRow(4, 25, 0),
        ];

        // Act
        tab.Update(rows);

        // Assert
        tab.SizeText.ShouldBe("4 achievements worth 41 points");
        tab.HardcoreText.ShouldBe("Unlocked 1 achievement worth 5 points");
        tab.CasualText.ShouldBe("Unlocked 2 achievements worth 11 Casual points");
        tab.AchievementsText.ShouldBe("4");
        tab.PointsText.ShouldBe("41");
    }

    [Fact]
    public void GivenASetWithoutAchievements_WhenItUpdates_ThenItSaysSoAsRaDoes()
    {
        // Arrange: a subset with leaderboards only
        var tab = new AchievementSetViewModel(new RcSubset(7, 18690, "Boards", RcSubset.TypeBonus, null, 0, 3), _badges);

        // Act
        tab.Update([]);

        // Assert
        tab.SizeText.ShouldBe("There are no achievements for this set yet.");
        tab.HasHardcoreText.ShouldBeFalse();
        tab.HasCasualText.ShouldBeFalse();
    }

    /// <summary>A row of set 7, unlocked in the given modes (rc_client's UNLOCKED_* bits; the Casual bit as the mode's).</summary>
    private AchievementViewModel CreateRow(uint id, uint points, uint modes) =>
        new(new RcAchievement(id, $"Achievement {id}", "", points,
            modes != 0 ? RcAchievement.StateUnlocked : RcAchievement.StateActive, 3, 0, modes & RcAchievement.UnlockedSoftcore,
            0, "", null, null, UnlockedModes: modes, SubsetId: 7), _badges, null);
}
