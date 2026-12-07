using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DSPicoRA.Companion.Features.Engine;
using DSPicoRA.Companion.Features.Settings;
using DSPicoRA.Companion.Shared;
using DSPicoRA.Companion.Shared.Mvvm;

namespace DSPicoRA.Companion.Features.Account;

/// <summary>
/// The RetroAchievements account: the login form (setup strip), the user in the sidebar and on Settings, log out, and
/// "Keep me logged in". The password goes to the engine and is dropped; the settings get the username, and the token goes
/// only into the OS credential store, only when the user keeps the login (the engine does that: this side never sees it).
/// </summary>
public partial class AccountViewModel : ViewModelBase
{
    private readonly CompanionEngine _engine;
    /// <summary>Unlocks RetroAchievements hasn't answered yet: logging out drops rc_client's queue with them.</summary>
    private readonly Func<int> _unsentUnlocks;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLoginForm), nameof(Busy))]
    private bool _isLoggedIn;
    /// <summary>The start logs in with the saved login: the strip says so instead of showing the form.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLoginForm), nameof(Busy), nameof(LoggedOutText))]
    private bool _savedLoginRunning;
    public bool ShowLoginForm => !IsLoggedIn && !SavedLoginRunning;
    /// <summary>The sidebar's line while no one is logged in.</summary>
    public string LoggedOutText => SavedLoginRunning ? "Logging in…" : "Not logged in";
    /// <summary>A login is on its way, typed or saved: the account step's ring turns.</summary>
    public bool Busy => LoginBusy || SavedLoginRunning;

    /// <summary>"Keep me logged in": in the form it goes with the next login; while logged in (Settings) it applies at once.</summary>
    [ObservableProperty] private bool _keepLoggedIn;
    /// <summary>The OS credential store works here; otherwise both checkboxes are disabled and the line under them says
    /// why. Until the engine has asked the store (moments after the start) the box is offered: a login ticked by then and
    /// not kept says so after the login.</summary>
    [ObservableProperty] private bool _keepLoggedInAvailable = true;
    [ObservableProperty] private string _keepLoggedInTip = "Saves a RetroAchievements login key on this PC. Your password is never saved.";
    /// <summary>Why the store can't be used here ("No keyring service found"), or null.</summary>
    [ObservableProperty] private string? _keepLoggedInUnavailable;
    /// <summary>Where a kept login goes: "Windows Credential Manager", "your keyring", "the macOS Keychain".</summary>
    [ObservableProperty] private string _storeName = "";
    /// <summary>What the user should know about the saved login (expired, not saved, offline), or null.</summary>
    [ObservableProperty] private string? _loginNotice;
    [ObservableProperty] private string _userName = "";
    [ObservableProperty] private string _userPointsText = "";
    /// <summary>Both of the account's scores: the line shows only the mode in effect.</summary>
    [ObservableProperty] private string _userPointsTip = "";
    [ObservableProperty] private string _loginUser = "";
    [ObservableProperty] private string _loginPassword = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LoginButtonText), nameof(Busy))]
    private bool _loginBusy;
    public string LoginButtonText => LoginBusy ? "Logging in…" : "Log in";
    [ObservableProperty] private string? _loginError;

    public AccountViewModel(CompanionEngine engine, CompanionSettings settings, Func<int> unsentUnlocks)
    {
        _engine = engine;
        _unsentUnlocks = unsentUnlocks;
        _loginUser = settings.Username ?? "";
        _keepLoggedIn = settings.KeepLoggedIn;
        _savedLoginRunning = CompanionEngine.HasSavedLogin(settings);
    }

    // the box follows the engine's saved choice once after each login (Apply), without sending it back
    private bool _keepFromEngine = true;
    private bool _applyingKeep;

    partial void OnKeepLoggedInChanged(bool value)
    {
        // in the form it waits for the login; on Settings, logged in, it applies now
        if (IsLoggedIn && !_applyingKeep)
            _ = _engine.SetKeepLoggedInAsync(value);
    }

    [RelayCommand]
    private async Task Login()
    {
        if (string.IsNullOrWhiteSpace(LoginUser) || string.IsNullOrEmpty(LoginPassword))
        {
            LoginError = "Enter your RetroAchievements username and password.";
            return;
        }
        LoginBusy = true;
        LoginError = null;
        try
        {
            var r = await _engine.LoginAsync(LoginUser.Trim(), LoginPassword, KeepLoggedIn && KeepLoggedInAvailable);
            if (!r.Ok)
                LoginError = r.Error ?? $"Login failed ({r.Code}). Check the username and password, then try again.";
        }
        finally
        {
            LoginPassword = ""; // never kept
            LoginBusy = false;
        }
    }

    /// <summary>Log out was asked for while unlocks are on their way: the in-window dialog asks first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LogoutDialogTitle), nameof(LogoutDialogText))]
    private bool _showLogoutDialog;

    public string LogoutDialogTitle => _unsentUnlocks() == 1
        ? "1 unlock hasn't reached RetroAchievements yet"
        : $"{_unsentUnlocks()} unlocks haven't reached RetroAchievements yet";

    public string LogoutDialogText => _unsentUnlocks() == 1
        ? "If you log out now, you lose the unlock that hasn't been sent yet, and it won't count on your profile.\n\n" +
          "Stay logged in until RetroAchievements has taken it."
        : "If you log out now, you lose the unlocks that haven't been sent yet, and they won't count on your profile.\n\n" +
          "Stay logged in until RetroAchievements has taken them.";

    [RelayCommand]
    private Task Logout()
    {
        if (_unsentUnlocks() > 0)
        {
            ShowLogoutDialog = true;
            return Task.CompletedTask;
        }
        return _engine.LogoutAsync();
    }

    [RelayCommand]
    private void StayLoggedIn() => ShowLogoutDialog = false;

    [RelayCommand]
    private Task LogoutAnyway()
    {
        ShowLogoutDialog = false;
        return _engine.LogoutAsync();
    }

    /// <summary>The unlocks on their way changed: the dialog follows, and goes once RetroAchievements has answered them all.</summary>
    public void OnUnsentUnlocksChanged()
    {
        if (!ShowLogoutDialog)
            return;
        if (_unsentUnlocks() == 0)
            ShowLogoutDialog = false;
        else
        {
            OnPropertyChanged(nameof(LogoutDialogTitle));
            OnPropertyChanged(nameof(LogoutDialogText));
        }
    }

    /// <summary>The tooltip of both "Keep me logged in" checkboxes.</summary>
    public static string KeepLoggedInTipFor(SavedLoginStore store) => store.Available
        ? $"Saves a RetroAchievements login key in {store.Name}. Your password is never saved."
        : $"Can't keep you logged in on this system: {store.UnavailableReason}.";

    public void Apply(EngineStatus s)
    {
        // once a login has finished, the box shows what the engine saved: the form's tick isn't kept where the store
        // can't be used. After that, Settings' box is the user's to switch.
        if (s.User == null || s.LoggingIn)
            _keepFromEngine = true;
        else if (_keepFromEngine)
        {
            _keepFromEngine = false;
            _applyingKeep = true;
            KeepLoggedIn = s.KeepLoggedIn;
            _applyingKeep = false;
        }
        IsLoggedIn = s.User != null;
        SavedLoginRunning = s.SavedLogin && s.User == null;
        LoginNotice = s.LoginNotice;
        if (s.LoginStore is { } store)
        {
            KeepLoggedInAvailable = store.Available;
            KeepLoggedInTip = KeepLoggedInTipFor(store);
            KeepLoggedInUnavailable = store.Available ? null : $"Not available: {store.UnavailableReason}";
            StoreName = store.Name;
        }
        UserName = s.User?.DisplayName ?? "";
        // the score of the mode in effect: RA keeps hardcore points and Casual points apart
        UserPointsText = s.User == null ? ""
            : s.HardcoreActive ? Wording.Plural(s.User.Score, "hardcore point") : Wording.Plural(s.User.ScoreSoftcore, "Casual point");
        UserPointsTip = s.User == null ? ""
            : $"Your RetroAchievements account, all games:\n{Wording.Plural(s.User.Score, "hardcore point")}\n" +
              Wording.Plural(s.User.ScoreSoftcore, "Casual point");
    }
}
