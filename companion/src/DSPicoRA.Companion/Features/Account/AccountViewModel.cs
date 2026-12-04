using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DSPicoRA.Companion.Features.Engine;
using DSPicoRA.Companion.Features.Settings;
using DSPicoRA.Companion.Shared;
using DSPicoRA.Companion.Shared.Mvvm;

namespace DSPicoRA.Companion.Features.Account;

/// <summary>
/// The RetroAchievements account: the login form (setup strip), the user in the sidebar and on Settings, log out.
/// The password goes to the engine and is dropped; only the username is saved (CompanionSettings).
/// </summary>
public partial class AccountViewModel : ViewModelBase
{
    private readonly CompanionEngine _engine;
    /// <summary>Unlocks RetroAchievements hasn't answered yet: logging out drops rc_client's queue with them.</summary>
    private readonly Func<int> _unsentUnlocks;

    [ObservableProperty] private bool _isLoggedIn;
    [ObservableProperty] private string _userName = "";
    [ObservableProperty] private string _userPointsText = "";
    /// <summary>Both of the account's scores: the line shows only the mode in effect.</summary>
    [ObservableProperty] private string _userPointsTip = "";
    [ObservableProperty] private string _loginUser = "";
    [ObservableProperty] private string _loginPassword = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LoginButtonText))]
    private bool _loginBusy;
    public string LoginButtonText => LoginBusy ? "Logging in…" : "Log in";
    [ObservableProperty] private string? _loginError;

    public AccountViewModel(CompanionEngine engine, CompanionSettings settings, Func<int> unsentUnlocks)
    {
        _engine = engine;
        _unsentUnlocks = unsentUnlocks;
        _loginUser = settings.Username ?? "";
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
            var r = await _engine.LoginAsync(LoginUser.Trim(), LoginPassword);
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

    public void Apply(EngineStatus s)
    {
        IsLoggedIn = s.User != null;
        UserName = s.User?.DisplayName ?? "";
        // the score of the mode in effect: RA keeps hardcore points and Casual points apart
        UserPointsText = s.User == null ? ""
            : s.HardcoreActive ? Wording.Plural(s.User.Score, "hardcore point") : Wording.Plural(s.User.ScoreSoftcore, "Casual point");
        UserPointsTip = s.User == null ? ""
            : $"Your RetroAchievements account, all games:\n{Wording.Plural(s.User.Score, "hardcore point")}\n" +
              Wording.Plural(s.User.ScoreSoftcore, "Casual point");
    }
}
