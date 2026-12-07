using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.Features.Engine;
using DSPicoRA.Companion.IntegrationTests.Support;
using DSPicoRA.Companion.Shared;

namespace DSPicoRA.Companion.IntegrationTests.Features.Account;

/// <summary>
/// "Keep me logged in" on the login form and on Settings: the token goes into the OS credential store (here one in
/// memory) only when the user keeps the login, and leaves it with log out or when the box goes off. Never the password,
/// never a file.
/// </summary>
public class KeepLoggedInTests : IDisposable
{
    private const string Token = "tok-keep-123";

    // each test gets its own server that takes tester's password, and its own companion with an empty store
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public KeepLoggedInTests()
    {
        _server = new RaServerMock();
        _server.GivenLogin("tester", "secret", token: Token);
        _app = new CompanionHarness(_server);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenTheBoxIsTicked_WhenLoggingIn_ThenTheTokenIsInTheStoreAndInNoFileOrLog()
    {
        // Arrange
        await WaitForTheFormAsync();
        _app.Click(_app.CheckBox("Keep me logged in"));

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitFor(() => _app.SecretStore.Entries.Count == 1, "the login in the store");
        _app.SecretStore.Entries[_app.LoginKey("tester")].ShouldBe(Token);
        _app.LoadSavedSettings().KeepLoggedIn.ShouldBeTrue();
        _app.SettingsAndLogText.ShouldNotContain(Token);
        _app.SettingsAndLogText.ShouldNotContain("secret\"");
    }

    [AvaloniaFact]
    public async Task GivenTheBoxIsNotTicked_WhenLoggingIn_ThenTheStoreStaysEmpty()
    {
        // Arrange
        await WaitForTheFormAsync();

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitFor(() => _app.ViewModel.Account.IsLoggedIn, "the login");
        _app.SecretStore.Entries.ShouldBeEmpty();
        _app.LoadSavedSettings().KeepLoggedIn.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task GivenAKeptLogin_WhenLoggingOut_ThenTheStoreIsEmptyAndTheChoiceStays()
    {
        // Arrange
        await LogInKeepingTheLoginAsync();
        await OpenSettingsAsync();

        // Act
        _app.Click(_app.Button("Log out"));

        // Assert
        await _app.WaitFor(() => _app.SecretStore.Entries.Count == 0, "the stored login to go");
        _app.ViewModel.Account.IsLoggedIn.ShouldBeFalse();
        _app.LoadSavedSettings().KeepLoggedIn.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task GivenAKeptLogin_WhenTurningItOffInSettings_ThenTheStoreIsEmptyAndTheUserStaysLoggedIn()
    {
        // Arrange
        await LogInKeepingTheLoginAsync();
        await OpenSettingsAsync();

        // Act
        _app.Click(_app.CheckBox("Keep me logged in on this PC"));

        // Assert
        await _app.WaitFor(() => _app.SecretStore.Entries.Count == 0, "the stored login to go");
        _app.ViewModel.Account.IsLoggedIn.ShouldBeTrue();
        _app.LoadSavedSettings().KeepLoggedIn.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task GivenALoginNotKept_WhenTurningItOnInSettings_ThenTheTokenIsStoredWithoutANewLogin()
    {
        // Arrange
        await WaitForTheFormAsync();
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitFor(() => _app.ViewModel.Account.IsLoggedIn, "the login");
        await OpenSettingsAsync();

        // Act
        _app.Click(_app.CheckBox("Keep me logged in on this PC"));

        // Assert
        await _app.WaitFor(() => _app.SecretStore.Entries.Count == 1, "the login in the store");
        _app.SecretStore.Entries[_app.LoginKey("tester")].ShouldBe(Token);
        _server.Calls("login2").Count.ShouldBe(1);
    }

    [AvaloniaFact]
    public async Task GivenTheStoreRefusesTheWrite_WhenLoggingInWithTheBoxTicked_ThenTheLoginCountsAndTheWindowSaysSo()
    {
        // Arrange
        await WaitForTheFormAsync();
        _app.SecretStore.WritesFail = true;
        _app.Click(_app.CheckBox("Keep me logged in"));

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitForText("Couldn't save the login in the test store; you'll need your password next time.");
        _app.ViewModel.Account.IsLoggedIn.ShouldBeTrue();
        _app.SecretStore.Entries.ShouldBeEmpty();
    }

    [AvaloniaFact]
    public async Task GivenTheStoreCantRemoveTheLogin_WhenLoggingOut_ThenTheNextStartWontUseItAndTheWindowSaysSo()
    {
        // Arrange
        await LogInKeepingTheLoginAsync();
        await OpenSettingsAsync();
        _app.SecretStore.DeletesFail = true;

        // Act
        _app.Click(_app.Button("Log out"));

        // Assert
        await _app.WaitForText(CompanionEngine.LoginNotRemoved("the test store"));
        var saved = _app.LoadSavedSettings();
        saved.LoginSaved.ShouldBeFalse();
        CompanionEngine.HasSavedLogin(saved).ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task GivenALoginNotKeptAndASlowStore_WhenSwitchingTheBoxOnAndOffQuickly_ThenNothingStaysStored()
    {
        // Arrange
        await WaitForTheFormAsync();
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitFor(() => _app.ViewModel.Account.IsLoggedIn, "the login");
        await OpenSettingsAsync();
        _app.SecretStore.WriteDelay = TimeSpan.FromMilliseconds(500);
        await _app.WaitFor(() => _app.SecretStore.Finished.Count == 1, "the login's own removal (not kept)");
        _app.SecretStore.Finished.Clear();
        var box = _app.CheckBox("Keep me logged in on this PC");

        // Act
        _app.Click(box);
        _app.Click(box);

        // Assert
        await _app.WaitFor(() => _app.SecretStore.Finished.Count >= 2, "both store calls");
        _app.SecretStore.Entries.ShouldBeEmpty();
        _app.SecretStore.Finished.ShouldBe(["write", "delete"]);
        _app.LoadSavedSettings().KeepLoggedIn.ShouldBeFalse();
    }

    // ---------------- helpers

    /// <summary>The form, once the engine has asked the store whether it works (the box is enabled then).</summary>
    private Task WaitForTheFormAsync() =>
        _app.WaitFor(() => _app.ViewModel.Account.KeepLoggedInAvailable && _app.ShowsText("Log in to RetroAchievements"),
            "the login form with its Keep me logged in box");

    private async Task LogInKeepingTheLoginAsync()
    {
        await WaitForTheFormAsync();
        _app.Click(_app.CheckBox("Keep me logged in"));
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitFor(() => _app.SecretStore.Entries.Count == 1, "the login in the store");
    }

    /// <summary>The Settings page, where Log out and the Keep me logged in box are.</summary>
    private async Task OpenSettingsAsync()
    {
        _app.ViewModel.PageIndex = Pages.Settings;
        await _app.WaitForText("DS connection");
    }
}
