using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using DSPicoRA.Companion.Features.Engine;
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
        // a running game whose DS went quiet: the port stays open (the cart keeps USB power), so only the missing frames tell
        StateText = s.LinkLost ? "Link lost" : s.State switch
        {
            EngineState.WaitingForDs => "Waiting for DS",
            EngineState.ReadingInfo => "Connecting",
            EngineState.ConnectAppRunning => "DS ready",
            EngineState.WaitingForLogin => "Log in",
            EngineState.LoadingGame => "Loading",
            EngineState.Running => "Running",
            EngineState.NoGame => "No set",
            _ => "Error",
        };
        StateIsOk = s.State == EngineState.Running && !s.LinkLost;
        StateIsError = s.State == EngineState.Error;
        StateIsWarn = s.State is EngineState.NoGame or EngineState.WaitingForLogin || s.LinkLost;
        Message = s.LinkLost
            ? $"No frames from the DS since {s.LastFrameAt:HH:mm:ss}. Is the DS switched on, with the lid open and the game running? " +
              "Achievements wait until it sends again."
            : s.Message;

        var st = s.Stats;
        LinkLive = s.State == EngineState.Running && !s.LinkLost && st.PacketsPerSecond > 0;
        LinkEverLive |= LinkLive;
        // the pill already says "Waiting for DS"; the line only adds what the pill can't. It shows on every page, so for the
        // states the setup strip explains it gives a short summary, never a hash; the full message is its tooltip and in the log
        StatusLine = LinkLive ? "Link live"
            : s.LinkLost ? $"No data from the DS since {s.LastFrameAt:HH:mm}"
            : d.PortMissing ? $"{d.PortName} isn't available"
            : d.OldLoader ? "The DS needs the current RA loader"
            : d.DsError ? "The DS isn't answering"
            : d.GameError ? "The achievement set didn't load"
            : d.GameWarn ? "No achievement set for this ROM"
            : s.State is EngineState.WaitingForDs or EngineState.ConnectAppRunning or EngineState.ReadingInfo or EngineState.LoadingGame ? ""
            : s.Message;
        StatusDetail = string.Join(" · ", new[]
        {
            s.Port,
            s.Info != null ? $"game {s.Info.GameCode}" : null,
            LinkLive ? $"{st.PacketsPerSecond:F0} frames/s" : null,
        }.Where(x => x != null));
        PushLiveBar(LinkLive ? st.PacketsPerSecond : 0);
    }

    private void PushLiveBar(double packetsPerSecond)
    {
        LiveBars.RemoveAt(0);
        LiveBars.Add(packetsPerSecond <= 0 ? 0 : 2 + 8 * Math.Clamp(packetsPerSecond / 60.0, 0, 1));
    }
}
