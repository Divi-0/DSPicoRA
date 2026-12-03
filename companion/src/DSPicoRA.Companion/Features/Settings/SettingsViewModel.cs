using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DSPicoRA.Companion.Features.Account;
using DSPicoRA.Companion.Features.Connection;
using DSPicoRA.Companion.Features.Engine;
using DSPicoRA.Companion.Features.Mode;
using DSPicoRA.Companion.Shared;
using DSPicoRA.Companion.Shared.Mvvm;

namespace DSPicoRA.Companion.Features.Settings;

/// <summary>The Settings page: the DS port, the notification sound, and the account and mode boxes.</summary>
public partial class SettingsViewModel : ViewModelBase
{
    public const string AutoPort = "Auto (find the DSpico)";

    private readonly CompanionEngine _engine;
    private readonly CompanionSettings _settings;
    private readonly Action<int> _showPage;
    private bool _updatingPorts;

    public AccountViewModel Account { get; }
    public ModeViewModel Mode { get; }

    public ObservableCollection<string> Ports { get; } = [];
    [ObservableProperty] private string? _selectedPort;
    [ObservableProperty] private bool _playSound;

    public SettingsViewModel(CompanionEngine engine, CompanionSettings settings, AccountViewModel account, ModeViewModel mode,
        Action<int> showPage)
    {
        _engine = engine;
        _settings = settings;
        _showPage = showPage;
        Account = account;
        Mode = mode;
        _playSound = settings.PlaySound;
        RefreshPorts();
    }

    [RelayCommand]
    private void RefreshPorts()
    {
        _updatingPorts = true;
        var current = _settings.PortName;
        Ports.Clear();
        Ports.Add(AutoPort);
        foreach (var p in DsPorts.List())
            Ports.Add(p.Name);
        if (current != null && !Ports.Contains(current))
            Ports.Add(current);
        SelectedPort = current ?? AutoPort;
        _updatingPorts = false;
    }

    /// <summary>"Go to login": the login form is on Now playing.</summary>
    [RelayCommand]
    private void ShowLogin() => _showPage(Pages.NowPlaying);

    partial void OnPlaySoundChanged(bool value)
    {
        _settings.PlaySound = value;
        _settings.Save();
    }

    partial void OnSelectedPortChanged(string? value)
    {
        if (_updatingPorts || value == null)
            return;
        var port = value == AutoPort ? null : value;
        if (port != _settings.PortName)
            _engine.SetPort(port);
    }
}
