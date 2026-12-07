using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using DSPicoRA.Companion.Features.Engine;
using DSPicoRA.Companion.Shared.Mvvm;

namespace DSPicoRA.Companion.Features.Logs;

/// <summary>The Logs page: the DS and link figures at the top, the app's log lines below (ILogFeed).</summary>
public partial class LogsViewModel : ViewModelBase
{
    private const int MaxLogLines = 1000;

    public ObservableCollection<string> LogLines { get; } = [];

    [ObservableProperty] private string _dsText = "";
    [ObservableProperty] private string _statsText = "";
    [ObservableProperty] private string _planText = "";

    public void Add(string line)
    {
        LogLines.Add(line);
        while (LogLines.Count > MaxLogLines)
            LogLines.RemoveAt(0);
    }

    public void Apply(EngineStatus s)
    {
        DsText = s.Info != null
            ? $"{s.Port} · game {s.Info.GameCode} · hash {s.Info.Hash}"
            : s.Port ?? "No DSpico port";

        var st = s.Stats;
        // invariant numbers: the UI is English whatever the system locale
        StatsText = st.Packets == 0
            ? "No frame packets yet."
            : string.Create(CultureInfo.InvariantCulture,
                $"{st.PacketsPerSecond:F1} packets/s · {st.FramesEvaluated} frames evaluated · lost {st.Lost} · " +
                $"skipped (ARM9 / card lock / host) {st.SkipOwner} / {st.SkipLock} / {st.SkipHost} · misses {st.Misses}");
        PlanText = s.Plan == null
            ? ""
            : $"Watch list: {s.Plan.Entries.Count} entries, {s.Plan.PayloadBytes} bytes per frame" +
              (s.Plan.FitsEveryFrame ? "" : " (too big for every frame)") +
              (s.Plan.Unsupported.Count > 0 ? $", {s.Plan.Unsupported.Count} reads not supported" : "");
    }
}
