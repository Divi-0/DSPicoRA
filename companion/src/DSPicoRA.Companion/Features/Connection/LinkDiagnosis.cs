using DSPicoRA.Companion.Features.Engine;

namespace DSPicoRA.Companion.Features.Connection;

/// <summary>
/// What an engine status says about the way to the DS, in the window's terms: the status line and the setup strip both
/// read it. An error belongs to the game once the DS has sent a game hash (the set didn't load), to the DS before that
/// (port gone, no packets, a loader without the info block).
/// </summary>
/// <param name="SetTooBig">A game error: the set loaded, but its watch list is more than the DS can take.</param>
public sealed record LinkDiagnosis(
    bool PortMissing, string? Port, bool DsError, bool GameError, bool GameWarn, bool GameBusy, bool NoPackets, bool OldLoader,
    bool SetTooBig = false)
{
    /// <summary>The port at the start of a sentence: "COM3", or "The DSpico's port" when the engine doesn't know it.</summary>
    public string PortName => Port ?? "The DSpico's port";

    public static LinkDiagnosis Of(EngineStatus s)
    {
        // a port that can't be opened is a cable or port problem: say so, keep the system's wording for the tooltip and log
        bool portMissing = s.State == EngineState.Error && s.Message.StartsWith("Can't open ", StringComparison.Ordinal);
        bool hashKnown = s.Info?.Hash != null;
        bool dsError = s.State == EngineState.Error && (portMissing || !hashKnown);
        // port open, nothing arrives; every other DS error means a loader older than this companion
        bool noPackets = dsError && s.Message.StartsWith("The port is open but no frame packets", StringComparison.Ordinal);
        return new LinkDiagnosis(
            PortMissing: portMissing,
            Port: s.Port,
            DsError: dsError,
            GameError: s.State == EngineState.Error && !dsError,
            GameWarn: s.State == EngineState.NoGame,
            GameBusy: s.State is EngineState.ReadingInfo or EngineState.LoadingGame,
            NoPackets: noPackets,
            OldLoader: dsError && !portMissing && !noPackets,
            SetTooBig: s.State == EngineState.Error && !dsError &&
                       s.Message.StartsWith(CompanionEngine.SetTooBigPrefix, StringComparison.Ordinal));
    }
}
