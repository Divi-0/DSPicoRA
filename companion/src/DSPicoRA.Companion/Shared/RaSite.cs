namespace DSPicoRA.Companion.Shared;

/// <summary>Addresses on the RetroAchievements site of the host the companion talks to (the settings' host override).</summary>
public static class RaSite
{
    /// <summary>
    /// The site's root, without a trailing slash, for a host as rc_client_set_host takes it (null: retroachievements.org;
    /// no scheme: http).
    /// </summary>
    public static string BaseUrl(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return "https://retroachievements.org";
        host = host.Trim().TrimEnd('/');
        return host.Contains("://", StringComparison.Ordinal) ? host : "http://" + host;
    }

    /// <summary>An achievement's page on the site: https://retroachievements.org/achievement/658011.</summary>
    public static Uri AchievementPage(string? host, uint id) => new($"{BaseUrl(host)}/achievement/{id}");
}
