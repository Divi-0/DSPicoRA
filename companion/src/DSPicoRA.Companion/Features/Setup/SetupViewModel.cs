using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DSPicoRA.Companion.Features.Account;
using DSPicoRA.Companion.Features.Connection;
using DSPicoRA.Companion.Features.Engine;
using DSPicoRA.Companion.Shared;
using DSPicoRA.Companion.Shared.Mvvm;

namespace DSPicoRA.Companion.Features.Setup;

/// <summary>
/// "Getting started" on Now playing while no game runs: the strip of three steps (account, DS, game), the text about the
/// first step not done, and that step's action (the login form, the way to the port setting).
/// </summary>
public partial class SetupViewModel : ViewModelBase
{
    /// <summary>
    /// The stock DSpico firmware starts USB only 3 times per power-up of the cart, and with the cable in the cart stays on
    /// across DS restarts: each start of dspicora.nds uses one. Only unplugging the cable gives them back. The same steps
    /// as dspicora.nds' own "USB can't start again" screen.
    /// </summary>
    public const string UsbLimitRecovery =
        "If dspicora.nds says USB can't start again: switch the DS off, unplug the DSpico's USB cable, plug it back in, " +
        "then switch the DS on.";

    private readonly Action<int> _showPage;

    public SetupViewModel(AccountViewModel account, Action<int> showPage)
    {
        Account = account;
        _showPage = showPage;
    }

    /// <summary>The login form of the account step.</summary>
    public AccountViewModel Account { get; }

    [ObservableProperty] private bool _dsSeen;
    /// <summary>The current step while no game runs: 1 account, 2 DS, 3 game (the first one not done).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccountCurrent), nameof(DsCurrent), nameof(GameCurrent))]
    private int _step = 1;
    public bool AccountCurrent => Step == 1;
    public bool DsCurrent => Step == 2;
    public bool GameCurrent => Step == 3;
    /// <summary>The DS step failed (port gone, no packets, a loader without the info block): its node turns red.</summary>
    [ObservableProperty] private bool _dsError;
    /// <summary>The DS sent a game hash but the achievement set didn't load: the game node turns red.</summary>
    [ObservableProperty] private bool _gameError;
    /// <summary>A game runs but RetroAchievements has no set for it: the game node shows a warning.</summary>
    [ObservableProperty] private bool _gameWarn;
    /// <summary>The companion is reading the game from the DS or loading its set: the game node's ring turns.</summary>
    [ObservableProperty] private bool _gameBusy;
    [ObservableProperty] private string _title = "No game running";
    [ObservableProperty] private string _hint = "";
    /// <summary>The port can't be opened: the strip links to the port setting.</summary>
    [ObservableProperty] private bool _showSettingsHint;

    [RelayCommand]
    private void ShowSettings() => _showPage(Pages.Settings);

    public void Apply(EngineStatus s, LinkDiagnosis d)
    {
        ShowSettingsHint = d.PortMissing;
        // a DS error wins over an earlier tick
        DsError = d.DsError;
        GameError = d.GameError;
        GameWarn = d.GameWarn;
        // one ring at a time, the current step's: the DS is read while the login is still on its way (a kept login
        // slower than the port), but the game ring waits for the account step. Two rings at once read as both still
        // to do, and the game's went off again while the game waited for the login.
        GameBusy = d.GameBusy && s.User != null;
        DsSeen = !d.DsError && (s.Info != null || s.State is EngineState.ConnectAppRunning or EngineState.ReadingInfo
            or EngineState.LoadingGame or EngineState.Running or EngineState.NoGame);
        if (s.Game != null)
            return; // the strip only shows while no game runs: it keeps its last text meanwhile

        bool loggedIn = s.User != null;
        // the first step not done is the current one, and the text under the strip is about that step only
        Step = !loggedIn ? 1 : !DsSeen ? 2 : 3;
        // the user's words, not the engine's: no "stub", "frame packets" or "info block" here (those stay in the log)
        const string loadFailedPrefix = "Loading the game failed: ";
        (Title, Hint) = s.State switch
        {
            // the start logs in with the saved login: no form, the account step's ring turns
            _ when !loggedIn && s.SavedLogin => ($"Logging in as {Account.LoginUser}…",
                s.LoginStore is { } store ? $"With the login saved in {store.Name}." : "With your saved login."),
            _ when !loggedIn => ("Log in to RetroAchievements",
                "Your password goes only to retroachievements.org and is never saved on this PC."),
            // no port name here: "There's no The port" read like a typo (user's wording, 2026-12-04)
            _ when d.PortMissing => ("Can't reach the DS",
                // a no-break space keeps "the DS." together: alone on the second line it looked lost
                "There's no DSpico port on this PC. Plug the DSpico's USB cable into this PC and start dspicora.nds on the DS."),
            _ when d.NoPackets => ("The DS isn't answering",
                $"{d.PortName} is open, but the DS sends nothing. Start dspicora.nds on the DS, then a game from Pico Launcher.\n\n" +
                UsbLimitRecovery),
            // dspicora.nds carries the loader that goes with this companion and installs it on every start
            _ when d.OldLoader => ("The DS needs the current RA loader",
                "Start dspicora.nds on the DS again: it installs the loader that goes with this companion. Details are in Logs.\n\n" +
                UsbLimitRecovery),
            EngineState.Error => ("The achievement set didn't load",
                (s.Message.StartsWith(loadFailedPrefix, StringComparison.Ordinal) ? s.Message[loadFailedPrefix.Length..] : s.Message).TrimEnd('.')
                + ". The companion tried 4 times. Check this PC's internet connection, then restart the game on the DS to try again."),
            EngineState.WaitingForDs => ("Start dspicora.nds on the DS",
                "Open it from Pico Launcher with the DSpico's USB cable plugged into this PC. Pico Launcher comes back when a connection is established."),
            EngineState.ConnectAppRunning => ("Start a game from Pico Launcher", "Its achievement set loads here as soon as the game boots."),
            // the engine's message carries the ROM hash: that stays in Logs, not under the strip
            EngineState.NoGame => ("No achievement set for this ROM",
                "RetroAchievements doesn't recognise this ROM: the game has no set yet, or this version of it isn't supported. The ROM hash is in Logs."),
            EngineState.LoadingGame => ("Loading the achievement set", "Fetching it from retroachievements.org."),
            EngineState.ReadingInfo => ("Connecting to the game", "Asking the DS which game is running."),
            _ => ("Connecting to the game", s.Message),
        };
    }
}
