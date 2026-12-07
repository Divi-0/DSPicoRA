namespace DSPicoRA.Companion.Features.PointerMisses;

/// <summary>
/// rcheevos kept reading bytes the DS didn't send (the same reads in two learning rounds in a row, 2 s apart): most
/// likely a pointer the watch plan doesn't follow, so achievements that read there may never unlock. What a report on
/// GitHub needs: the game, where the player was (rich presence) and how long into the game, the reads that missed and
/// the versions.
/// </summary>
/// <param name="Title">The game's title on RetroAchievements.</param>
/// <param name="GameId">The game's id on RetroAchievements.</param>
/// <param name="Hash">The ROM hash the set was loaded for.</param>
/// <param name="RichPresence">The game's rich presence when the misses were seen; null when the set has none.</param>
/// <param name="AfterLoad">How long the set had been loaded when the misses were seen.</param>
/// <param name="Hardcore">The mode the game ran in.</param>
/// <param name="Reads">The reads that missed (RA address, bytes read), in address order.</param>
/// <param name="Versions">The app's User-Agent: DSPicoRA's, the stub's and rcheevos' versions.</param>
public sealed record PointerMissReport(
    string Title, uint GameId, string Hash, string? RichPresence, TimeSpan AfterLoad, bool Hardcore,
    IReadOnlyList<(uint Address, int Bytes)> Reads, string Versions)
{
    /// <summary>The missed reads the log and the details list by address; the details count the rest.</summary>
    public const int ListedReads = 8;
}
