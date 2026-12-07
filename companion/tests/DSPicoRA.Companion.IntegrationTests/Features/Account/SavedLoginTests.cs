using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.Features.Engine;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Account;

/// <summary>A start with a kept login that the server takes: logged in without the form, the waiting game loads.</summary>
public class SavedLoginTests : IDisposable
{
    private const string Token = "tok-saved-456";

    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public SavedLoginTests()
    {
        _server = new RaServerMock();
        _server
            .GivenTokenLogin("tester", Token, softcoreScore: 9)
            .GivenGame(CompanionHarness.Hash, TestSets.TwoAchievements(_server.Url));
        _app = new CompanionHarness(_server, savedLogin: ("tester", Token));
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenAKeptLogin_WhenTheCompanionStarts_ThenItLogsInWithTheTokenAndTheGameLoads()
    {
        // Arrange: a kept login for tester in the store, the DS running a game (constructor)

        // Act: the start (constructor)

        // Assert
        await _app.WaitForRunningGame();
        _app.ShowsText("9 Casual points").ShouldBeTrue();
        var login = _server.Calls("login2").ShouldHaveSingleItem();
        login.Form["u"].ShouldBe("tester");
        login.Form["t"].ShouldBe(Token);
        login.Form["p"].ShouldBeNull();
        _app.SettingsAndLogText.ShouldNotContain(Token);
    }

    [AvaloniaFact]
    public async Task GivenAKeptLogin_WhenTheCompanionStarts_ThenTheFormNeverShows()
    {
        // Arrange: a kept login for tester in the store (constructor)
        bool formShown = false;
        _app.ViewModel.Account.PropertyChanged += (_, _) => formShown |= _app.ViewModel.Account.ShowLoginForm;

        // Act: the start (constructor)

        // Assert
        await _app.WaitFor(() => _app.ViewModel.Account.IsLoggedIn, "the login");
        formShown.ShouldBeFalse();
        _app.ViewModel.Account.ShowLoginForm.ShouldBeFalse();
    }
}

/// <summary>A start with a kept login the server no longer takes (it expired, or the password changed on the site).</summary>
public class ExpiredSavedLoginTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public ExpiredSavedLoginTests()
    {
        _server = new RaServerMock();
        _server.GivenTokenLoginRejected("expired_token");
        _app = new CompanionHarness(_server, savedLogin: ("tester", "tok-old"));
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenTheServerRefusesTheKeptLogin_WhenTheCompanionStarts_ThenItIsRemovedAndTheFormAsksForThePassword()
    {
        // Arrange: an expired login for tester in the store (constructor)

        // Act: the start (constructor)

        // Assert
        await _app.WaitForText(CompanionEngine.SavedLoginExpired);
        _app.SecretStore.Entries.ShouldBeEmpty();
        _app.TextBox("RetroAchievements username").Text.ShouldBe("tester");
        _app.CheckBox("Keep me logged in").IsChecked.ShouldBe(true);
        _app.Button("Log in").IsEnabled.ShouldBeTrue();
    }
}

/// <summary>A start with a kept login while RetroAchievements can't be reached: the login stays kept, the form usable.</summary>
public class SavedLoginOfflineTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public SavedLoginOfflineTests()
    {
        _server = new RaServerMock();
        _server.GivenLoginServerDown();
        _app = new CompanionHarness(_server, savedLogin: ("tester", "tok-kept"));
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenTheServerIsDown_WhenTheCompanionStarts_ThenTheLoginStaysKeptAndTheFormIsUsable()
    {
        // Arrange: a kept login for tester in the store, the server down (constructor)

        // Act: the start (constructor)

        // Assert
        await _app.WaitForText(CompanionEngine.SavedLoginRetrying);
        _app.SecretStore.Entries[_app.LoginKey("tester")].ShouldBe("tok-kept");
        _app.Button("Log in").IsEnabled.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task GivenTheServerIsDown_WhenTheCompanionStarts_ThenTheKeptLoginIsTriedAgain()
    {
        // Arrange: a kept login for tester in the store, the server down (constructor)

        // Act: the start (constructor)

        // Assert
        await _app.WaitFor(() => _server.Calls("login2").Count >= 2, "a second try", timeoutMs: 15000);
        _server.Calls("login2").ShouldAllBe(c => c.Form["t"] == "tok-kept");
        _app.SecretStore.Entries.Count.ShouldBe(1);
    }
}

/// <summary>A kept login that gets no answer while the user logs in with the password: the password login waits for the
/// saved one's try on its way instead of being turned away.</summary>
public class SavedLoginRetryWhilePasswordTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public SavedLoginRetryWhilePasswordTests()
    {
        _server = new RaServerMock();
        // the saved token's tries get a slow outage; the password gets through
        _server
            .GivenTokenLoginServerDown(TimeSpan.FromSeconds(2))
            .GivenLogin("tester", "secret", token: "tok-new");
        _app = new CompanionHarness(_server, savedLogin: ("tester", "tok-kept"));
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenARetryOfTheKeptLoginIsOnItsWay_WhenLoggingInWithThePassword_ThenTheLoginGoesThrough()
    {
        // Arrange: the first try failed, and a retry is waiting for the server
        await _app.WaitForText(CompanionEngine.SavedLoginRetrying);
        await _app.WaitForStatus(s => s.LoggingIn, "a retry of the saved login on its way", timeoutMs: 15000);
        _app.TextBox("RetroAchievements username").Text = ""; // the form has the saved username already

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitFor(() => _app.ViewModel.Account.IsLoggedIn, "the password login");
        _app.ViewModel.Account.LoginError.ShouldBeNull();
        _server.Calls("login2").ShouldHaveSingleItem(c => c.Form["p"] == "secret");
    }
}

/// <summary>A credential store that takes long to write (a keyring waiting for its unlock prompt): the game doesn't wait.</summary>
public class SlowStoreWriteTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public SlowStoreWriteTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret", token: "tok-new")
            .GivenGame(CompanionHarness.Hash, TestSets.TwoAchievements(_server.Url));
        _app = new CompanionHarness(_server, secretStore: new InMemorySecretStore { WriteDelay = TimeSpan.FromSeconds(10) });
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenTheStoreWritesSlowly_WhenLoggingInWithTheBoxTicked_ThenTheGameLoadsBeforeTheLoginIsStored()
    {
        // Arrange
        await _app.WaitFor(() => _app.ViewModel.Account.KeepLoggedInAvailable && _app.ShowsText("Log in to RetroAchievements"),
            "the login form with its Keep me logged in box");
        _app.Click(_app.CheckBox("Keep me logged in"));

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitForRunningGame();
        _app.SecretStore.Finished.ShouldBeEmpty();
    }
}

/// <summary>A kept login for one user, then a login as another: the first one's entry goes.</summary>
public class SavedLoginOtherUserTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public SavedLoginOtherUserTests()
    {
        _server = new RaServerMock();
        // the old user's kept login gets no answer it can use (the start keeps it and shows the form); the new user's
        // password works
        _server.GivenLogin("newuser", "secret", token: "tok-new");
        _app = new CompanionHarness(_server, savedLogin: ("olduser", "tok-old"));
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenAKeptLoginForAnotherUser_WhenLoggingInWithTheBoxTicked_ThenOnlyTheNewLoginIsKept()
    {
        // Arrange
        await _app.WaitFor(() => _app.ViewModel.Account.ShowLoginForm, "the login form");
        _app.TextBox("RetroAchievements username").Text = "";

        // Act
        _app.LogInThroughTheForm("newuser", "secret");

        // Assert
        await _app.WaitFor(() => _app.SecretStore.Entries.ContainsKey(_app.LoginKey("newuser")), "the new login in the store");
        _app.SecretStore.Entries.Keys.ShouldBe([_app.LoginKey("newuser")]);
    }
}

/// <summary>A system without a credential store (no Secret Service on a Linux box, say): the option isn't offered.</summary>
public class NoSecretStoreTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public NoSecretStoreTests()
    {
        _server = new RaServerMock();
        _app = new CompanionHarness(_server, secretStore: new InMemorySecretStore("No keyring service found"));
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenNoCredentialStore_WhenTheFormShows_ThenTheBoxIsDisabledAndSaysWhy()
    {
        // Arrange: a store that can't be used (constructor)

        // Act: the start (constructor)

        // Assert
        await _app.WaitForText("Not available: No keyring service found");
        var box = _app.CheckBox("Keep me logged in");
        box.IsEnabled.ShouldBeFalse();
        box.IsChecked.ShouldBe(false);
    }
}

/// <summary>"Keep me logged in" was on, but this system has no credential store any more: the login doesn't keep it,
/// and the box says so.</summary>
public class KeepLoggedInWithoutStoreTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public KeepLoggedInWithoutStoreTests()
    {
        _server = new RaServerMock();
        _server.GivenLogin("tester", "secret");
        // the settings say a login is kept; the store can't hold one
        _app = new CompanionHarness(_server, secretStore: new InMemorySecretStore("No keyring service found"),
            savedLogin: ("tester", "tok-gone"));
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenTheBoxWasOnAndNoStore_WhenLoggingIn_ThenTheBoxShowsOff()
    {
        // Arrange
        await _app.WaitFor(() => _app.ViewModel.Account.ShowLoginForm, "the login form");
        _app.TextBox("RetroAchievements username").Text = ""; // the form has the saved username already

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitFor(() => _app.ViewModel.Account.IsLoggedIn && !_app.ViewModel.Account.KeepLoggedIn,
            "the box to follow the saved choice");
        _app.LoadSavedSettings().KeepLoggedIn.ShouldBeFalse();
    }
}

/// <summary>The credential store throws when asked whether it works (a native library that fails to load).</summary>
public class ThrowingSecretStoreTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public ThrowingSecretStoreTests()
    {
        _server = new RaServerMock();
        _app = new CompanionHarness(_server, secretStore: new InMemorySecretStore { ProbeThrows = true });
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenTheStoreThrows_WhenTheCompanionStarts_ThenTheFormShowsWithTheBoxDisabled()
    {
        // Arrange: a store that throws (constructor)

        // Act: the start (constructor)

        // Assert
        await _app.WaitForText("Not available: The credential store didn't start");
        _app.ViewModel.Account.ShowLoginForm.ShouldBeTrue();
        _app.CheckBox("Keep me logged in").IsEnabled.ShouldBeFalse();
    }
}
