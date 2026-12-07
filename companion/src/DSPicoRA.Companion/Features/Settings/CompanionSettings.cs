using System.IO.Abstractions;
using System.Text.Json;
using System.Text.Json.Serialization;
using DSPicoRA.Companion.Features.Achievements;

namespace DSPicoRA.Companion.Features.Settings;

/// <summary>
/// Saved in the user's app data folder (Windows: %APPDATA%\DSPicoRA\settings.json, Linux: ~/.config/DSPicoRA).
/// Holds the RetroAchievements username, never the password or the login token. With <see cref="KeepLoggedIn"/> the
/// token goes into the OS credential store (Shared/Secrets), never into this file; without it the token lives only in
/// memory (rc_client) and every start asks for the password. A file from an older version that still has a "Token" is
/// rewritten without it when it is loaded.
/// </summary>
public sealed class CompanionSettings
{
    public string? Username { get; set; }
    /// <summary>"Keep me logged in": the user's choice (off unless ticked).</summary>
    public bool KeepLoggedIn { get; set; }
    /// <summary>A login for <see cref="Username"/> went into the OS credential store and hasn't been removed: only then
    /// does a start log in by itself. Logging out clears it first, so a start never logs back in even when removing the
    /// stored login failed. Not the token, only the fact.</summary>
    public bool LoginSaved { get; set; }
    /// <summary>Serial port name, or null to find the DSpico automatically.</summary>
    public string? PortName { get; set; }
    /// <summary>RetroAchievements host override (null = retroachievements.org).</summary>
    public string? Host { get; set; }
    public bool PlaySound { get; set; } = true;
    /// <summary>The mode for a settings file without one. Casual until RetroAchievements approves DSPicoRA for hardcore:
    /// until then the server refuses hardcore unlocks ("Unknown Emulator"). Set it to true on approval, for RA's
    /// recommendation of Hardcore on by default.</summary>
    public const bool DefaultHardcore = false;

    /// <summary>The mode the user chose: Hardcore or Casual (the default, see <see cref="DefaultHardcore"/>). Hardcore
    /// only becomes active from a fresh game start (see CompanionEngine.SetHardcoreAsync).</summary>
    public bool Hardcore { get; set; } = DefaultHardcore;
    /// <summary>The user switched to Hardcore once after the note that RetroAchievements doesn't count DSPicoRA's
    /// Hardcore unlocks yet; the switch doesn't ask again. Drop the note on approval (with <see cref="DefaultHardcore"/>).</summary>
    public bool HardcoreNoticeSeen { get; set; }
    /// <summary>The achievement list's sort order, as the RA site's key (see AchievementSort); null = "Unlocked first".</summary>
    public string? AchievementSort { get; set; }

    [JsonIgnore]
    public string? FilePath { get; private set; }

    private static readonly IFileSystem RealFileSystem = new FileSystem();

    /// <summary>Where <see cref="FilePath"/> lives: the real disk, or a MockFileSystem in tests.</summary>
    private IFileSystem _fileSystem = RealFileSystem;

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DSPicoRA", "settings.json");

    /// <param name="path">The settings file; null means <see cref="DefaultPath"/>.</param>
    /// <param name="fileSystem">The file system that holds it (and that <see cref="Save"/> writes to); null means the
    /// real one.</param>
    public static CompanionSettings Load(string? path = null, IFileSystem? fileSystem = null)
    {
        path ??= DefaultPath;
        fileSystem ??= RealFileSystem;
        CompanionSettings s;
        bool hadToken = false;
        try
        {
            if (fileSystem.File.Exists(path))
            {
                string json = fileSystem.File.ReadAllText(path);
                using (var doc = JsonDocument.Parse(json))
                    hadToken = doc.RootElement.ValueKind == JsonValueKind.Object &&
                               doc.RootElement.EnumerateObject().Any(p => p.NameEquals("Token"));
                s = JsonSerializer.Deserialize(json, SettingsJson.Default.CompanionSettings) ?? new();
            }
            else
                s = new();
        }
        catch (JsonException)
        {
            s = new();
        }
        s.FilePath = path;
        s._fileSystem = fileSystem;
        if (hadToken)
            s.Save(); // older versions stored the login token: never keep it on disk
        return s;
    }

    public void Save()
    {
        var fs = _fileSystem;
        var path = FilePath ?? DefaultPath;
        fs.Directory.CreateDirectory(fs.Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        fs.File.WriteAllText(tmp, JsonSerializer.Serialize(this, SettingsJson.Default.CompanionSettings));
        if (!OperatingSystem.IsWindows())
            fs.File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        fs.File.Move(tmp, path, overwrite: true);
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(CompanionSettings))]
internal partial class SettingsJson : JsonSerializerContext;
