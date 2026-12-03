using System.Net.Http.Headers;
using System.Text;

namespace DSPicoRA.Companion.Shared.Http;

/// <summary>The typed client for the RetroAchievements API (registered in <see cref="CompanionServices"/>).</summary>
public sealed class RaApiClient : IRaApiClient
{
    private readonly HttpClient _http;

    public RaApiClient(HttpClient http)
    {
        _http = http;
    }

    public async Task<RaApiResponse> SendAsync(string url, string? post, string? contentType = null,
        CancellationToken ct = default)
    {
        try
        {
            using var request = new HttpRequestMessage(post == null ? HttpMethod.Get : HttpMethod.Post, url);
            if (post != null)
            {
                request.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(post));
                request.Content.Headers.ContentType =
                    MediaTypeHeaderValue.Parse(contentType ?? "application/x-www-form-urlencoded");
            }
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            var body = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            return new RaApiResponse((int)response.StatusCode, body);
        }
        catch (Exception ex)
        {
            // no answer: no connection, a timeout, a host that isn't a URL
            return RaApiResponse.Failed(ex.Message);
        }
    }
}
