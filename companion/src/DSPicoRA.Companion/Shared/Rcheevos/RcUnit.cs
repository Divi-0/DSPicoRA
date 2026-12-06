namespace DSPicoRA.Companion.Shared.Rcheevos;

/// <summary>What rc_client evaluates as one whole (dspra_shim.h DSPRA_UNIT_*).</summary>
public enum RcUnitKind
{
    Achievement = 0,
    Leaderboard = 1,
    RichPresence = 2,
}

/// <summary>
/// One thing rc_client evaluates now: an active achievement, a leaderboard it processes in this mode, or rich presence,
/// with the indices (<see cref="MemRef.Index"/>) of every memref it reads, its pointers' memrefs included. A unit whose
/// reads all come in one packet sees them as one moment of the game.
/// </summary>
public sealed record RcUnit(RcUnitKind Kind, uint Id, IReadOnlyList<int> MemRefs);
