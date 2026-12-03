using System.Net;
using System.Text;
using DSPicoRA.Companion.Features.Achievements;
using DSPicoRA.Companion.Shared.Http;
using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.Tests.Features.Achievements;

/// <summary>The RA game page's unlock counts, recovered from the patch data's rates and the game's player count.</summary>
public class UnlockCountsTests
{
    private static readonly (uint Total, uint Hardcore)[] Unlocks =
        [(1467, 1063), (812, 401), (233, 120), (57, 31), (9, 2), (0, 0), (1200, 1200)];

    // the RA API the player count is asked from (each test sets its answer)
    private readonly IRaApiClient _api;

    public UnlockCountsTests()
    {
        _api = Substitute.For<IRaApiClient>();
    }

    [Theory]
    [InlineData(1483u, false)] // the user has played: the server divides by players_total
    [InlineData(1483u, true)]  // the user never played: the server divides by players_total + 1
    [InlineData(9876u, false)]
    [InlineData(9876u, true)]
    public void GivenRatesFromFewerThanTenThousandPlayers_WhenRecoveringTheCounts_ThenTheyAreExact(uint playersTotal,
        bool userNeverPlayed)
    {
        // Arrange
        uint rateDivisor = userNeverPlayed ? playersTotal + 1 : playersTotal;
        var achievements = Unlocks
            .Select((unlocks, index) => CreateAchievement((uint)index + 1, unlocks.Total, unlocks.Hardcore, rateDivisor))
            .ToList();

        // Act
        var counts = UnlockCounts.FromRates(achievements, playersTotal);

        // Assert
        for (int index = 0; index < Unlocks.Length; index++)
            counts[(uint)index + 1].ShouldBe(new UnlockCount(Unlocks[index].Total, Unlocks[index].Hardcore, playersTotal));
    }

    [Fact]
    public void GivenAnUnpromotedAchievement_WhenRecoveringTheCounts_ThenItGetsNone()
    {
        // Arrange: no rarities
        var unpromoted = new RcAchievement(1, "", "", 10, RcAchievement.StateActive, 3, 0, 0, 0, "", null, null);

        // Act
        var counts = UnlockCounts.FromRates([unpromoted], 1483);

        // Assert
        counts.ShouldBeEmpty();
    }

    [Fact]
    public void GivenAnUnknownPlayerCount_WhenRecoveringTheCounts_ThenNoAchievementGetsOne()
    {
        // Arrange
        var promoted = CreateAchievement(2, totalUnlocks: 10, hardcoreUnlocks: 5, rateDivisor: 100);

        // Act
        var counts = UnlockCounts.FromRates([promoted], 0);

        // Assert
        counts.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(null, "https://retroachievements.org/dorequest.php")]
    [InlineData("localhost:8080/", "http://localhost:8080/dorequest.php")]
    [InlineData("https://stage.retroachievements.org", "https://stage.retroachievements.org/dorequest.php")]
    public void GivenAHost_WhenBuildingTheRequestUrl_ThenItIsTheOneRcClientUses(string? host, string expected)
    {
        // Arrange: the host (parameter)

        // Act
        string url = UnlockCounts.DoRequestUrl(host);

        // Assert
        url.ShouldBe(expected);
    }

    [Fact]
    public async Task GivenTheServerAnswersAchievementWonData_WhenFetchingThePlayerCount_ThenItIsTotalPlayers()
    {
        // Arrange
        _api.SendAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(JsonAnswer(
            """{"Success":true,"AchievementID":119247,"Response":{"NumEarned":611,"TotalPlayers":1483,"GameID":11730,"RecentWinner":[]}}"""));

        // Act
        uint? players = await UnlockCounts.FetchPlayersTotalAsync(_api, null, "tester", "tok", 119247,
            TestContext.Current.CancellationToken);

        // Assert
        players.ShouldBe(1483u);
        await _api.Received(1).SendAsync("https://retroachievements.org/dorequest.php",
            "r=achievementwondata&u=tester&t=tok&a=119247&c=1", Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GivenTheServerAnswersWithAFailure_WhenFetchingThePlayerCount_ThenThereIsNone()
    {
        // Arrange
        _api.SendAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(JsonAnswer("""{"Success":false,"Error":"nope"}"""));

        // Act
        uint? players = await UnlockCounts.FetchPlayersTotalAsync(_api, null, "u", "t", 1,
            TestContext.Current.CancellationToken);

        // Assert
        players.ShouldBeNull();
    }

    [Fact]
    public async Task GivenTheServerCantBeReached_WhenFetchingThePlayerCount_ThenThereIsNone()
    {
        // Arrange
        _api.SendAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(RaApiResponse.Failed("no route to host"));

        // Act
        uint? players = await UnlockCounts.FetchPlayersTotalAsync(_api, null, "u", "t", 1,
            TestContext.Current.CancellationToken);

        // Assert
        players.ShouldBeNull();
    }

    [Fact]
    public async Task GivenTheServerAnswersWithSomethingOtherThanJson_WhenFetchingThePlayerCount_ThenThereIsNone()
    {
        // Arrange
        _api.SendAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(JsonAnswer("<html>maintenance</html>"));

        // Act
        uint? players = await UnlockCounts.FetchPlayersTotalAsync(_api, null, "u", "t", 1,
            TestContext.Current.CancellationToken);

        // Assert
        players.ShouldBeNull();
    }

    // RAWeb GetAchievementSetsAction: min(100, round((unlocks + 1) * 100 / rateDivisor, 2))
    private static float Rate(uint unlocks, uint rateDivisor) =>
        (float)Math.Min(100, Math.Round((unlocks + 1) * 100.0 / rateDivisor, 2));

    /// <summary>An achievement whose rarities are what the server sends for these unlock counts.</summary>
    private static RcAchievement CreateAchievement(uint id, uint totalUnlocks, uint hardcoreUnlocks, uint rateDivisor) =>
        new(id, "", "", 10, RcAchievement.StateActive, 3, 0, 0, 0, "", null, null,
            Rarity: Rate(totalUnlocks, rateDivisor), RarityHardcore: Rate(hardcoreUnlocks, rateDivisor));

    /// <summary>A 200 answer from the RA API with this body.</summary>
    private static RaApiResponse JsonAnswer(string json) => new((int)HttpStatusCode.OK, Encoding.UTF8.GetBytes(json));
}
