namespace DSPicoRA.Companion.Shared.Http;

/// <summary>An answer from the RetroAchievements API: the HTTP status and body, or no answer at all.</summary>
public sealed record RaApiResponse(int Status, byte[] Body, string? Error = null)
{
    /// <summary>RC_API_SERVER_RESPONSE_RETRYABLE_CLIENT_ERROR: no answer arrived (no connection, timeout); rc_client retries.</summary>
    public const int NoAnswer = -2;

    public bool IsSuccess => Status is >= 200 and <= 299;

    public static RaApiResponse Failed(string error) => new(NoAnswer, [], error);
}

/// <summary>
/// The RetroAchievements API (dorequest.php): rc_client's server calls and the companion's own requests. The typed
/// client's handler puts the client's User-Agent on every request (<see cref="RaUserAgentHandler"/>).
/// </summary>
public interface IRaApiClient
{
    /// <summary>
    /// One request: a GET when <paramref name="post"/> is null, otherwise a POST of it (form data when
    /// <paramref name="contentType"/> is null). Never throws: a request without an answer comes back as
    /// <see cref="RaApiResponse.NoAnswer"/>.
    /// </summary>
    Task<RaApiResponse> SendAsync(string url, string? post, string? contentType = null, CancellationToken ct = default);
}
