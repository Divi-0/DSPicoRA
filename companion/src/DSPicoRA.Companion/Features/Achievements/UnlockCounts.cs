using System.Text.Json;
using DSPicoRA.Companion.Shared.Http;
using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.Features.Achievements;

/// <summary>How many players have an achievement, as the RA game page shows it: "1,467 (1,063) of 1,483".</summary>
public readonly record struct UnlockCount(uint Total, uint Hardcore, uint Players);

/// <summary>
/// The RA site's unlock counts for a loaded set. The patch data rc_client reads carries only rates; RAWeb's
/// GetAchievementSetsAction computes them as <c>min(100, round((unlocks + 1) * 100 / D, 2))</c>, where D is the game's
/// players_total, plus 1 when the requesting user has never played the game. One <c>r=achievementwondata</c> request
/// gives players_total (its "TotalPlayers"), and with it the counts follow from the rates: exactly while D stays under
/// 10,000 (the rates' two decimals then resolve single unlocks), to within D / 20,000 above that.
/// </summary>
public static class UnlockCounts
{
    /// <summary>
    /// Counts for every promoted achievement (rate above 0), by achievement id. Empty when the player count is unknown.
    /// </summary>
    public static Dictionary<uint, UnlockCount> FromRates(IEnumerable<RcAchievement> achievements, uint playersTotal)
    {
        var result = new Dictionary<uint, UnlockCount>();
        if (playersTotal == 0)
            return result;
        var rated = achievements.Where(a => a.Rarity > 0).ToList();
        uint d = PickDenominator(rated, playersTotal);
        foreach (var a in rated)
        {
            uint total = Math.Min(Unlocks(a.Rarity, d), playersTotal);
            uint hardcore = Math.Min(Unlocks(a.RarityHardcore, d), total);
            result[a.Id] = new UnlockCount(total, hardcore, playersTotal);
        }
        return result;
    }

    private static uint Unlocks(float rate, uint d) =>
        (uint)Math.Max(0, Math.Round(rate * (double)d / 100) - 1);

    /// <summary>
    /// D is players_total or players_total + 1, and the server doesn't say which. Rates computed from the right D land
    /// on whole unlock counts (within the rounding), so take the one whose rates do. Capped rates (100) carry no signal.
    /// </summary>
    private static uint PickDenominator(List<RcAchievement> rated, uint players)
    {
        double Miss(uint d) => rated.Where(a => a.Rarity < 100).Sum(a =>
            Off(a.Rarity * (double)d / 100) + Off(a.RarityHardcore * (double)d / 100));
        static double Off(double x) => Math.Abs(x - Math.Round(x));
        return Miss(players + 1) < Miss(players) ? players + 1 : players;
    }

    /// <summary>
    /// The game's player count (RA's "TotalPlayers", games.players_total) through <c>r=achievementwondata</c> for one of
    /// its achievements, asking for a single recent winner. Null when the server can't be asked or doesn't answer.
    /// </summary>
    public static async Task<uint?> FetchPlayersTotalAsync(IRaApiClient api, string? host, string username, string token,
        uint achievementId, CancellationToken ct = default)
    {
        string post = $"r=achievementwondata&u={Uri.EscapeDataString(username)}&t={Uri.EscapeDataString(token)}" +
                      $"&a={achievementId}&c=1";
        var answer = await api.SendAsync(DoRequestUrl(host), post, ct: ct).ConfigureAwait(false);
        if (!answer.IsSuccess)
            return null;
        try
        {
            using var doc = JsonDocument.Parse(answer.Body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("Success", out var ok) || ok.ValueKind != JsonValueKind.True
                || !root.TryGetProperty("Response", out var r) || r.ValueKind != JsonValueKind.Object
                || !r.TryGetProperty("TotalPlayers", out var p) || !p.TryGetUInt32(out uint players))
                return null;
            return players;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The dorequest.php URL for a host as rc_client_set_host takes it (null: retroachievements.org; no scheme: http).</summary>
    public static string DoRequestUrl(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return "https://retroachievements.org/dorequest.php";
        host = host.Trim().TrimEnd('/');
        if (!host.Contains("://", StringComparison.Ordinal))
            host = "http://" + host;
        return host + "/dorequest.php";
    }
}
