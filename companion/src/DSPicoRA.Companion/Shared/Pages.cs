namespace DSPicoRA.Companion.Shared;

/// <summary>
/// The window's pages, in the sidebar's order (its selected index). Features that link to another page get a
/// <c>showPage</c> callback from the shell and pass one of these.
/// </summary>
public static class Pages
{
    public const int NowPlaying = 0, Achievements = 1, Logs = 2, Settings = 3;
}
