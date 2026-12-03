namespace DSPicoRA.Companion.Shared.Http;

/// <summary>
/// media.retroachievements.org: achievement and game badges, user pictures. The typed client's handler puts the client's
/// User-Agent on every request (<see cref="RaUserAgentHandler"/>).
/// </summary>
public interface IRaMediaClient
{
    /// <summary>The file at <paramref name="url"/>. Throws <see cref="HttpRequestException"/> when the server has none.</summary>
    Task<byte[]> GetBytesAsync(string url, CancellationToken ct = default);
}
