using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DSPicoRA.Companion.Features.Engine;
using DSPicoRA.Companion.Features.Settings;
using DSPicoRA.Companion.Shared.Mvvm;

namespace DSPicoRA.Companion.Features.Mode;

/// <summary>
/// The Casual/Hardcore switch: left Casual, right Hardcore. Its label is the mode unlocks count in; a Hardcore switched on
/// mid-game shows as pending until the game is restarted on the DS (the engine keeps the game in Casual until then), and
/// the in-window restart dialog says how.
/// </summary>
public partial class ModeViewModel : ViewModelBase
{
    /// <summary>Until RetroAchievements approves DSPicoRA for Hardcore, the server refuses its Hardcore unlocks
    /// ("Unknown Emulator"). Said wherever Hardcore can be chosen.</summary>
    public const string HardcoreNotCounted =
        "Hardcore unlocks don't count yet. RetroAchievements hasn't approved DSPicoRA for Hardcore.";

    private readonly CompanionEngine _engine;
    private readonly CompanionSettings _settings;

    public ModeViewModel(CompanionEngine engine, CompanionSettings settings)
    {
        _engine = engine;
        _settings = settings;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HardcoreActive), nameof(ModeText), nameof(ModeTip), nameof(ModeName), nameof(ModeNote),
        nameof(ModeIndex), nameof(HardcoreLabel))]
    private bool _hardcoreSelected = CompanionSettings.DefaultHardcore;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HardcoreActive), nameof(ModeText), nameof(ModeTip), nameof(ModeName), nameof(ModeNote),
        nameof(HardcoreLabel))]
    private bool _hardcorePending;
    private bool _updatingMode;
    private int _modeRequests;
    public bool HardcoreActive => HardcoreSelected && !HardcorePending;
    public string ModeName => HardcoreActive ? "Hardcore" : "Casual";
    public string ModeText => !HardcoreSelected ? "Casual" : HardcorePending ? "Hardcore after restart" : "Hardcore";
    /// <summary>The mode control's chosen segment: 0 Casual, 1 Hardcore (also while Hardcore waits for the restart).</summary>
    public int ModeIndex
    {
        get => HardcoreSelected ? 1 : 0;
        set => HardcoreSelected = value == 1;
    }
    /// <summary>The Hardcore segment's label: it names the wait while the running game stays in Casual.</summary>
    public string HardcoreLabel => HardcoreSelected && HardcorePending ? "Hardcore after restart" : "Hardcore";
    public string ModeTip => (!HardcoreSelected
        ? "You play in Casual. Click Hardcore to switch. A running game switches when you restart it on the DS."
        : HardcorePending
            ? "Hardcore starts when you restart the game on the DS. Until then, this game plays in Casual. Click Casual to stay in Casual."
            : "You play in Hardcore. Click Casual to switch, also during a game.")
        + "\n\n" + HardcoreNotCounted;
    /// <summary>The Settings page's Mode box: the mode now, how to change it, and that Hardcore doesn't count yet, each
    /// its own paragraph.</summary>
    public string ModeNote => (HardcoreSelected
            ? HardcorePending
                ? "You play in Hardcore from the next game start. This game plays in Casual until you restart it on the DS."
                : "You play in Hardcore. Leaderboards run."
            : "You play in Casual. Leaderboards only run in Hardcore.")
        + "\n\nChange the mode with the switch at the top of the window. Casual starts right away, Hardcore when you start a game fresh."
        + "\n\n" + HardcoreNotCounted;

    partial void OnHardcoreSelectedChanged(bool value)
    {
        if (_updatingMode)
            return;
        // the first switch to Hardcore says first that its unlocks don't count yet; the switch stays on Casual meanwhile
        if (value && !_settings.HardcoreNoticeSeen)
        {
            ShowHardcoreNotice = true;
            // after the click's own write: a change made while the switch's binding writes doesn't reach the switch
            Dispatcher.UIThread.Post(() =>
            {
                _updatingMode = true;
                HardcoreSelected = false;
                _updatingMode = false;
            });
            return;
        }
        _ = SetModeAsync(value);
    }

    /// <summary>The in-window note before the first switch to Hardcore: its unlocks don't count yet.</summary>
    [ObservableProperty] private bool _showHardcoreNotice;

    [RelayCommand]
    private void StayInCasual() => ShowHardcoreNotice = false;

    [RelayCommand]
    private void SwitchToHardcore()
    {
        _settings.HardcoreNoticeSeen = true;
        _settings.Save();
        ShowHardcoreNotice = false;
        HardcoreSelected = true;
    }

    /// <summary>The action on RetroAchievements' "Unknown Emulator" notice.</summary>
    public void SwitchToCasual() => HardcoreSelected = false;

    private async Task SetModeAsync(bool hardcore)
    {
        _modeRequests++;
        try
        {
            // Hardcore chosen while a game runs in Casual: say how to restart it (the in-window dialog)
            ShowRestartDialog = await _engine.SetHardcoreAsync(hardcore);
        }
        finally
        {
            _modeRequests--;
        }
    }

    /// <summary>The in-window dialog after Hardcore was switched on mid-game: the game stays Casual until restarted.</summary>
    [ObservableProperty] private bool _showRestartDialog;

    [RelayCommand]
    private void CloseRestartDialog() => ShowRestartDialog = false;

    public void Apply(EngineStatus s)
    {
        // the switch follows the engine, except while a click of its own is still on the way there
        if (_modeRequests == 0)
        {
            _updatingMode = true;
            HardcoreSelected = s.Hardcore;
            _updatingMode = false;
        }
        HardcorePending = s.HardcorePending;
    }
}
