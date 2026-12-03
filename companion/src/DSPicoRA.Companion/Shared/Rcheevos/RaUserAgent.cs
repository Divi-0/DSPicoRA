namespace DSPicoRA.Companion.Shared.Rcheevos;

/// <summary>
/// The User-Agent every request to RetroAchievements carries (one per app: RA requires a single client identity).
/// <see cref="RcClient"/> adds the DS-side build's core part when a game's stub reports it; the HTTP handler reads it.
/// </summary>
public sealed class RaUserAgent
{
    private volatile string _current = RcClient.ClientUserAgent;

    /// <summary>The User-Agent now: <see cref="RcClient.ClientUserAgent"/>, plus the core part once a stub reported its
    /// version. Read from any thread.</summary>
    public string Current => _current;

    /// <summary>
    /// The DS-side build that delivers the game's data ("0.1.0"); null for a stub without a version. It stays in the
    /// User-Agent until the next game reports its own, so retries of that game's unlocks carry it too.
    /// </summary>
    public void SetStubVersion(string? stubVersion) => _current = RcClient.BuildUserAgent(stubVersion);
}
