using System.Net;

namespace DSPicoRA.Companion.Tests.Support;

/// <summary>Stands in for the network at the bottom of an HTTP pipeline: answers 200 with an empty JSON object and
/// keeps the User-Agent each request arrived with.</summary>
public sealed class RecordingHandler : HttpMessageHandler
{
    private readonly List<string> _userAgents = [];

    public IReadOnlyList<string> UserAgents => _userAgents;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        lock (_userAgents)
            _userAgents.Add(request.Headers.UserAgent.ToString());
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
    }
}
