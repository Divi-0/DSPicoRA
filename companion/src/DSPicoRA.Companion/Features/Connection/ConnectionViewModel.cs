using System.Collections.ObjectModel;
using Avalonia.Automation;
using CommunityToolkit.Mvvm.ComponentModel;
using DSPicoRA.Companion.Features.Engine;
using DSPicoRA.Companion.Shared;
using DSPicoRA.Companion.Shared.Mvvm;

namespace DSPicoRA.Companion.Features.Connection;

/// <summary>The status row at the top of the window: the state pill, the status line, the packet strip and the link detail.</summary>
public partial class ConnectionViewModel : ViewModelBase
{
    private const int LiveBarCount = 40;

    [ObservableProperty] private string _stateText = "Starting";
    [ObservableProperty] private bool _stateIsOk;
    [ObservableProperty] private bool _stateIsWarn;
    [ObservableProperty] private bool _stateIsError;
    [ObservableProperty] private string _statusLine = "";
    [ObservableProperty] private string _statusDetail = "";
    [ObservableProperty] private bool _linkLive;
    /// <summary>The packet strip appears once the link has been live; before that it would only draw empty slots.</summary>
    [ObservableProperty] private bool _linkEverLive;
    /// <summary>Screen readers announce the status line when it changes: an error at once, the rest when they're free.</summary>
    [ObservableProperty] private AutomationLiveSetting _statusLive = AutomationLiveSetting.Polite;
    /// <summary>The engine's full message: the status line's tooltip.</summary>
    [ObservableProperty] private string _message = "";

    public ObservableCollection<double> LiveBars { get; } = [];

    public ConnectionViewModel()
    {
        for (int i = 0; i < LiveBarCount; i++)
            LiveBars.Add(0);
    }

    public void Apply(EngineStatus s, LinkDiagnosis d)
    {
        // logged out, the setup strip's current step is the account, whatever the DS does: the pill says the same
        bool loggedOut = s.User == null && s.State != EngineState.Error;
        // the start logs in with the saved login: nothing for the user to do yet
        bool savedLogin = loggedOut && s.SavedLogin;
        // a running game whose DS went quiet: the port stays open (the cart keeps USB power), so only the missing frames tell
        // an error names its cause in the pill's few words; the status line and the setup strip say the rest
        StateText = s.LinkLost ? "Link lost"
            : savedLogin ? "Logging in"
            : loggedOut ? "Log in"
            : d.PortMissing ? "No port"
            : d.NoPackets ? "DS silent"
            : d.OldLoader ? "Update loader"
            : d.SetTooBig ? "Set too big"
            : d.GameError ? "Set failed"
            : s.State switch
            {
                EngineState.WaitingForDs => "Waiting for DS",
                EngineState.ReadingInfo => "Connecting",
                EngineState.ConnectAppRunning => "DS ready",
                EngineState.WaitingForLogin => "Log in",
                EngineState.LoadingGame => "Loading",
                EngineState.Running => "Running",
                EngineState.NoGame => "No set for this ROM",
                _ => "Error",
            };
        StateIsOk = s.State == EngineState.Running && !s.LinkLost;
        StateIsError = s.State == EngineState.Error;
        StatusLive = StateIsError ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite;
        StateIsWarn = !StateIsError && ((loggedOut && !savedLogin) || s.State is EngineState.NoGame or EngineState.WaitingForLogin ||
                                        s.LinkLost);
        Message = s.LinkLost
            ? $"No frames from the DS since {SinceText(s.LastFrameAt, true)}. Is the DS switched on, with the lid open and the game running? " +
              "Achievements wait until it sends again."
            : s.Message;

        var st = s.Stats;
        LinkLive = s.State == EngineState.Running && !s.LinkLost && st.PacketsPerSecond > 0;
        LinkEverLive |= LinkLive;
        // the pill already says "Waiting for DS"; the line only adds what the pill can't. It shows on every page, so for the
        // states the setup strip explains it gives a short summary, never a hash; the full message is its tooltip and in the log
        StatusLine = LinkLive ? "Link live"
            : s.LinkLost ? $"No data from the DS since {SinceText(s.LastFrameAt, false)}"
            : d.PortMissing ? $"{d.PortName} isn't available"
            : d.OldLoader ? "The DS needs the current RA loader"
            : d.DsError ? "The DS isn't answering"
            : d.SetTooBig ? "This set reads more than the DS can send"
            : d.GameError ? "The achievement set didn't load"
            : d.GameWarn ? "No achievement set for this ROM"
            : s.State is EngineState.WaitingForDs or EngineState.ConnectAppRunning or EngineState.ReadingInfo or EngineState.LoadingGame ? ""
            : s.Message;
        StatusDetail = string.Join(" · ", new[]
        {
            s.Port,
            s.Info != null ? $"game {s.Info.GameCode}" : null,
            LinkLive ? $"{st.PacketsPerSecond:F0} packets/s" : null,
        }.Where(x => x != null));
        PushLiveBar(LinkLive ? st.PacketsPerSecond : 0);
    }

    private static string SinceText(DateTime? t, bool seconds) =>
        t is not { } at ? "a moment ago" : seconds ? Wording.TimeWithSeconds(at) : Wording.Time(at);

    private void PushLiveBar(double packetsPerSecond)
    {
        LiveBars.RemoveAt(0);
        LiveBars.Add(packetsPerSecond <= 0 ? 0 : 2 + 8 * Math.Clamp(packetsPerSecond / 60.0, 0, 1));
    }
}
