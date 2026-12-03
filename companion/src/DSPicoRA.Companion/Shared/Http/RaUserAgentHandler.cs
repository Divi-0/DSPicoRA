using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.Shared.Http;

/// <summary>
/// Sets the User-Agent of every request to RetroAchievements, API and media alike, to the client's one identity as it
/// is at that moment, core part included (RA requirement).
/// </summary>
public sealed class RaUserAgentHandler : DelegatingHandler
{
    private readonly RaUserAgent _userAgent;

    public RaUserAgentHandler(RaUserAgent userAgent)
    {
        _userAgent = userAgent;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.Remove("User-Agent");
        request.Headers.TryAddWithoutValidation("User-Agent", _userAgent.Current);
        return base.SendAsync(request, cancellationToken);
    }
}
