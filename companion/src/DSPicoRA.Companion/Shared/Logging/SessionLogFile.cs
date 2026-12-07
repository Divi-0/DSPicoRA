using System.Globalization;

namespace DSPicoRA.Companion.Shared.Logging;

/// <summary>
/// The log file of one run of the app, for bug reports: one file per start, named after the start time
/// (<c>2026-12-07_14-03-22.log</c>), in %LOCALAPPDATA%\DSPicoRA\logs (~/.local/share/DSPicoRA/logs on Linux). The app
/// never deletes a log file.
/// </summary>
public sealed class SessionLogFile
{
    /// <summary>The full path of this run's log file.</summary>
    public string Path { get; }

    /// <param name="directory">The folder of the session logs.</param>
    /// <param name="start">When the run started (local time): the file's name.</param>
    public SessionLogFile(string directory, DateTime start)
    {
        Path = System.IO.Path.Combine(directory, start.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture) + ".log");
    }

    /// <summary>The folder the app writes its session logs to.</summary>
    public static string DefaultDirectory => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DSPicoRA", "logs");
}
