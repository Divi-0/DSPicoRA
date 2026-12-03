namespace DSPicoRA.Companion.Shared.Http;

/// <summary>The typed client for the RetroAchievements media server (registered in <see cref="CompanionServices"/>).</summary>
public sealed class RaMediaClient : IRaMediaClient
{
    private readonly HttpClient _http;

    public RaMediaClient(HttpClient http)
    {
        _http = http;
    }

    public Task<byte[]> GetBytesAsync(string url, CancellationToken ct = default) => _http.GetByteArrayAsync(url, ct);
}
