namespace DSPicoRA.Companion.Features.Achievements;

/// <summary>
/// The player's progress in the running game, split by mode as RA's own progress bar splits it: hardcore unlocks, then
/// unlocks earned in Casual only. A hardcore unlock counts in Casual too; a Casual-only one doesn't count in Hardcore.
/// Unlocks RetroAchievements hasn't taken (on their way, or refused) are left out.
/// </summary>
public readonly record struct GameProgress(int Total, int Hardcore, int CasualOnly, uint PointsTotal, uint PointsHardcore,
    uint PointsCasualOnly, int Unsupported)
{
    /// <summary>The unlocks that count in a mode.</summary>
    public int Unlocked(bool hardcore) => hardcore ? Hardcore : Hardcore + CasualOnly;

    /// <summary>The points that count in a mode.</summary>
    public uint PointsUnlocked(bool hardcore) => hardcore ? PointsHardcore : PointsHardcore + PointsCasualOnly;
}
