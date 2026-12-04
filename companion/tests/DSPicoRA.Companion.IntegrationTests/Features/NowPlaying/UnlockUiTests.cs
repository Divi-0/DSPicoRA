using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.Features.Notifications;
using DSPicoRA.Companion.IntegrationTests.Support;
using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.IntegrationTests.Features.NowPlaying;

/// <summary>
/// A game on the simulated DS after a login through the form: the game reaches the Now Playing page, a RAM change
/// unlocks an achievement, and the page follows what the server answers to the unlock.
/// </summary>
public class UnlockUiTests : IDisposable
{
    // xunit builds the class for every test: each test gets its own server that takes the login and has the game, and
    // its own companion window; each test stubs how the server answers the unlock
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public UnlockUiTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.TwoAchievements(_server.Url));
        _app = new CompanionHarness(_server);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenAGameOnTheDS_WhenLoggingIn_ThenTheGameShowsUp()
    {
        // Arrange: the server takes the login and has the DS's game (constructor)

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitForText("Test Game");
        await _app.WaitForText("Coins 42"); // the rich presence, read from the DS
        _app.TextsWhere(t => t.StartsWith("In Casual: 0 of 2 achievements")).ShouldNotBeEmpty();
        _app.ShowsText("Nothing unlocked yet this session.").ShouldBeTrue();
        _app.ShowsText("Not logged in").ShouldBeFalse();
        _server.Calls("achievementsets").ShouldHaveSingleItem().Form["m"].ShouldBe(CompanionHarness.Hash);
        _server.Calls("startsession").ShouldNotBeEmpty();
    }

    [AvaloniaFact]
    public async Task GivenTheServerTakesTheUnlock_WhenAnAchievementTriggers_ThenItShowsAsAccepted()
    {
        // Arrange
        _server.GivenUnlockAccepted(101);
        await LogInAndWaitForTheGameAsync();

        // Act
        UnlockFirstSteps();

        // Assert
        await _app.WaitForText("Accepted by RetroAchievements");
        // the popup waits for the badge, which can come in just after the server's answer
        await _app.WaitFor(() => _app.Toasts.Any(t => t.Kind == ToastKind.Unlock && t.Title == "First Steps"),
            "the unlock popup");
        _app.Toasts.Last(t => t.UnlockId == 101).Event.ShouldBe("Unlocked · 5 points · Casual");
        _app.ShowsText("First Steps").ShouldBeTrue();
        _app.TextsWhere(t => t.StartsWith("In Casual: 1 of 2 achievements")).ShouldNotBeEmpty();
        _app.TextsWhere(t => t.StartsWith("Session since ") && t.EndsWith(" · 5 Casual points · 1 unlock")).ShouldNotBeEmpty();
        _app.ViewModel.Achievements.All.Single(a => a.Id == 101).IsSubmitAccepted.ShouldBeTrue();

        var award = _server.Calls("awardachievement").ShouldHaveSingleItem();
        award.Form["a"].ShouldBe("101");
        award.Form["u"].ShouldBe("tester");
        award.Form["h"].ShouldBe("0"); // Casual
        // the game's requests name the DS-side build as the core part
        award.UserAgent.ShouldContain($" {RcClient.CoreName}/");
        award.UserAgent.ShouldStartWith($"{RcClient.ClientName}/");
    }

    [AvaloniaFact]
    public async Task GivenTheServerTurnsTheUnlockDown_WhenAnAchievementTriggers_ThenTheReasonShows()
    {
        // Arrange
        const string reason = "Achievement 101 is not active";
        _server.GivenUnlockRejected(101, reason);
        await LogInAndWaitForTheGameAsync();

        // Act
        UnlockFirstSteps();

        // Assert
        await _app.WaitFor(() => _app.TextsWhere(t => t.StartsWith("Not accepted by RetroAchievements") && t.Contains(reason)).Count > 0,
            "the rejection on the Last unlock box");
        await _app.WaitFor(() => _app.Toasts.Any(t => t.UnlockId == 101), "the unlock popup");
        _app.ShowsText("First Steps").ShouldBeTrue();
        _app.ShowsText("Accepted by RetroAchievements").ShouldBeFalse();
        // the popup never said "Unlocked", and its refusal stays until clicked
        _app.Toasts.ShouldNotContain(t => t.Event.StartsWith("Unlocked"));
        var last = _app.Toasts.Last(t => t.UnlockId == 101);
        last.Kind.ShouldBe(ToastKind.UnlockRejected);
        last.Sticky.ShouldBeTrue();
        // a refused unlock doesn't count toward the session, nor in the game header
        _app.TextsWhere(t => t.StartsWith("Session since ") && t.EndsWith(" · 0 Casual points · 0 unlocks")).ShouldNotBeEmpty();
        _app.TextsWhere(t => t.StartsWith("In Casual: 0 of 2 achievements")).ShouldNotBeEmpty();
    }

    [AvaloniaFact]
    public async Task GivenTheServerIsDown_WhenAnAchievementTriggers_ThenTheHeaderDoesNotCountItYet()
    {
        // Arrange
        _server.GivenUnlockServerDown(101);
        await LogInAndWaitForTheGameAsync();

        // Act
        UnlockFirstSteps();

        // Assert
        await _app.WaitFor(() => _app.TextsWhere(t => t.Contains("1 waiting for RetroAchievements")).Count > 0,
            "the unlock waiting in the footer");
        _app.TextsWhere(t => t.StartsWith("In Casual: 0 of 2 achievements")).ShouldNotBeEmpty();
        _app.ViewModel.Game.BarAll.ShouldBe(0);
    }

    [AvaloniaFact]
    public async Task GivenARefusedUnlock_WhenAnotherAchievementTriggers_ThenTheRefusalStaysInSight()
    {
        // Arrange
        _server
            .GivenUnlockRejected(101, "Achievement 101 is not active")
            .GivenUnlockAccepted(102);
        await LogInAndWaitForTheGameAsync();
        UnlockFirstSteps();
        await _app.WaitFor(() => _app.TextsWhere(t => t.StartsWith("Not accepted by RetroAchievements")).Count > 0,
            "the first unlock's refusal");

        // Act: Coin Hoarder (0x02000010 = 5, TestSets)
        _app.Ds.Write8(0x02000010, 5);

        // Assert
        await _app.WaitForText("Coin Hoarder");
        await _app.WaitForText("Accepted by RetroAchievements");
        var earlier = _app.ViewModel.NowPlaying.EarlierUnlocks.ShouldHaveSingleItem();
        earlier.Title.ShouldBe("First Steps");
        earlier.IsRejected.ShouldBeTrue();
        _app.ViewModel.Achievements.All.Single(a => a.Id == 101).IsSubmitRejected.ShouldBeTrue();
        _app.ViewModel.Achievements.All.Single(a => a.Id == 102).IsSubmitAccepted.ShouldBeTrue();
        _app.TextsWhere(t => t.StartsWith("Session since ") && t.EndsWith(" · 10 Casual points · 1 unlock")).ShouldNotBeEmpty();
    }

    [AvaloniaFact]
    public async Task GivenOneServerOutage_WhenAnAchievementTriggers_ThenItGoesThroughOnceTheServerIsBack()
    {
        // Arrange
        _server.GivenUnlockAfterOneOutage(101);
        await LogInAndWaitForTheGameAsync();

        // Act
        UnlockFirstSteps();

        // Assert: rc_client keeps the unlock and tries again by itself
        await _app.WaitForText("Accepted by RetroAchievements", timeoutMs: 30000);
        var tries = _server.Calls("awardachievement");
        tries.Count.ShouldBeGreaterThanOrEqualTo(2);
        tries[0].Status.ShouldBe(503);
        tries[^1].Status.ShouldBe(200);
        tries.ShouldAllBe(t => t.Form["a"] == "101");
    }

    /// <summary>
    /// Logs in through the form; the engine then loads the DS's game, which ends on the Now Playing page. Waits for
    /// evaluated frames too: an achievement already true at its first evaluation waits for a reset, and never unlocks.
    /// </summary>
    private async Task LogInAndWaitForTheGameAsync()
    {
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForText("Test Game");
        await _app.WaitForRunningGame();
    }

    /// <summary>The game's first unlock: 0x02000001 = 3 and 0x02000002 = 7 (TestSets).</summary>
    private void UnlockFirstSteps()
    {
        _app.Ds.Write8(0x02000001, 3);
        _app.Ds.Write8(0x02000002, 7);
    }
}
