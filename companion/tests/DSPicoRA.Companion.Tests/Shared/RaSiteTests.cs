using DSPicoRA.Companion.Shared;

namespace DSPicoRA.Companion.Tests.Shared;

/// <summary>Links into the RetroAchievements site of the host the companion talks to.</summary>
public class RaSiteTests
{
    [Theory]
    [InlineData(null, "https://retroachievements.org/achievement/658011")]
    [InlineData("localhost:8080/", "http://localhost:8080/achievement/658011")]
    [InlineData("https://stage.retroachievements.org", "https://stage.retroachievements.org/achievement/658011")]
    public void GivenAHost_WhenBuildingAnAchievementPage_ThenItIsOnThatHostsSite(string? host, string expected)
    {
        // Arrange: the host (parameter)

        // Act
        var page = RaSite.AchievementPage(host, 658011);

        // Assert
        page.ToString().ShouldBe(expected);
    }
}
