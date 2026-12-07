using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;
using DSPicoRA.Companion.Shared;

namespace DSPicoRA.Companion.IntegrationTests.Features.Achievements;

/// <summary>
/// A game whose hash loads a bonus subset with its core set (TestSets.WithBonusSubset), in Casual. As on the RA game
/// page, the Achievements page has a tab per set and shows one set at a time, its leaderboards included; the game's own
/// progress is its core set's, and a subset counts its own players and completes on its own.
/// </summary>
public class SubsetTests : IDisposable
{
    // xunit builds the class for every test: each test gets its own server, which takes the login, has the game with
    // its subset and takes the subset's unlock, and its own companion in Casual
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public SubsetTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.WithBonusSubset(_server.Url))
            .GivenUnlockAccepted(701, achievementsRemaining: 0); // the subset's only achievement: nothing left of it
        _app = new CompanionHarness(_server);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenAGameWithABonusSubset_WhenItLoads_ThenTheAchievementsPageShowsTheBaseSetWithATabPerSet()
    {
        // Arrange: the server has the game with its subset (constructor)

        // Act
        await LogInAndWaitForTheGameAsync();

        // Assert: on the Achievements page
        _app.ViewModel.PageIndex = Pages.Achievements;
        await _app.WaitForText("Achievements · 0 of 2 unlocked");
        var page = _app.ViewModel.Achievements;
        page.Sets.Select(s => s.TabName).ShouldBe(["Base Set", "Bonus Stage, Bonus Subset"]);
        page.SelectedSet.ShouldNotBeNull().IsCore.ShouldBeTrue();
        page.Filtered.Select(a => a.Id).ShouldBe([101u, 102u], ignoreOrder: true);
        _app.SetTab("Base Set").ShouldNotBeNull();
        _app.ShowsText("2 achievements worth 15 points").ShouldBeTrue();
        // the sidebar counts every set's achievements; the toggle's chips count the shown set's
        page.CountText.ShouldBe("3");
        page.SetCountText.ShouldBe("2");
        page.Leaderboards.Sorted.Select(l => l.Id).ShouldBe([311u]);
        page.Leaderboards.CountText.ShouldBe("1");
    }

    [AvaloniaFact]
    public async Task GivenTheBaseSetIsShown_WhenTheSubsetsTabIsClicked_ThenThePageShowsTheSubset()
    {
        // Arrange
        await LogInAndWaitForTheGameAsync();
        _app.ViewModel.PageIndex = Pages.Achievements;
        await _app.WaitForText("Achievements · 0 of 2 unlocked");

        // Act
        _app.Click(_app.SetTab("Bonus Stage, Bonus Subset"));

        // Assert
        await _app.WaitForText("Achievements · 0 of 1 unlocked");
        var page = _app.ViewModel.Achievements;
        page.SelectedSet.ShouldNotBeNull().Title.ShouldBe("Bonus Stage");
        page.Filtered.Select(a => a.Id).ShouldBe([701u]);
        _app.ShowsText("Bonus Subset").ShouldBeTrue();
        _app.ShowsText("1 achievement worth 20 points").ShouldBeTrue();
        page.SetCountText.ShouldBe("1");
        page.Leaderboards.Sorted.Select(l => l.Id).ShouldBe([312u]);
    }

    [AvaloniaFact]
    public async Task GivenASubsetWithOneAchievement_WhenItUnlocks_ThenTheSubsetCompletesAndTheGameProgressStaysTheBaseSets()
    {
        // Arrange
        await LogInAndWaitForTheGameAsync();

        // Act: Bonus Coin (0x02000030 = 1, TestSets)
        _app.Ds.Write8(0x02000030, 1);

        // Assert
        await _app.WaitFor(() => _app.Toasts.Any(t => t.Event == "Subset complete" && t.Title == "Bonus Stage"),
            "the subset's completion popup");
        await _app.WaitFor(() => _app.ViewModel.Achievements.All.Single(a => a.Id == 701).IsSubmitAccepted,
            "the unlock accepted");
        _app.Toasts.ShouldNotContain(t => t.Event == "Set complete");
        _app.TextsWhere(t => t.StartsWith("In Casual: 0 of 2 achievements · 0 of 15 points")).ShouldNotBeEmpty();
        var bonus = _app.ViewModel.Achievements.Sets.Single(s => !s.IsCore);
        bonus.CasualText.ShouldBe("Unlocked 1 achievement worth 20 Casual points");
        bonus.HardcoreText.ShouldBeEmpty();
    }

    [AvaloniaFact]
    public async Task GivenAGameWithABonusSubset_WhenItLoads_ThenEachSetsPlayerCountIsAskedForAndItsRowsCountWithIt()
    {
        // Arrange: each set's achievements carry rates (TestSets.WithBonusSubset)

        // Act
        await LogInAndWaitForTheGameAsync();

        // Assert
        await _app.WaitFor(() => _app.ViewModel.Achievements.All.All(a => a.HasCounts), "every row's unlock counts");
        var asked = _server.Calls("achievementwondata").Select(c => c.Form["a"]).ToList();
        asked.Count.ShouldBe(2);
        asked.ShouldContain("701");
        asked.ShouldContain(a => a == "101" || a == "102");
    }

    /// <summary>
    /// Logs in through the form; the engine then loads the DS's game. Waits for evaluated frames too: an achievement
    /// already true at its first evaluation waits for a reset, and never unlocks.
    /// </summary>
    private async Task LogInAndWaitForTheGameAsync()
    {
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();
    }
}
