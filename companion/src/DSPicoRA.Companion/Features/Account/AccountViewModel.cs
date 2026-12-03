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

    [ObservableProperty] private bool _isLoggedIn;
    [ObservableProperty] private string _userName = "";
    [ObservableProperty] private string _userPointsText = "";
    [ObservableProperty] private string _loginUser = "";
    [ObservableProperty] private string _loginPassword = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LoginButtonText))]
    private bool _loginBusy;
    public string LoginButtonText => LoginBusy ? "Logging in…" : "Log in";
    [ObservableProperty] private string? _loginError;

    public AccountViewModel(CompanionEngine engine, CompanionSettings settings)
    {
        _engine = engine;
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

    [RelayCommand]
    private Task Logout() => _engine.LogoutAsync();

    public void Apply(EngineStatus s)
    {
        IsLoggedIn = s.User != null;
        UserName = s.User?.DisplayName ?? "";
        // the score of the mode in effect: RA keeps hardcore points and Casual points apart
        UserPointsText = s.User == null ? ""
            : s.HardcoreActive ? Wording.Plural(s.User.Score, "hardcore point") : Wording.Plural(s.User.ScoreSoftcore, "Casual point");
    }
}
