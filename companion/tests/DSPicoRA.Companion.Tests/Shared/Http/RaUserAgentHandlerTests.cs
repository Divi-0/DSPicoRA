using DSPicoRA.Companion.Shared.Http;
using DSPicoRA.Companion.Shared.Rcheevos;
using DSPicoRA.Companion.Tests.Support;

namespace DSPicoRA.Companion.Tests.Shared.Http;

/// <summary>Every request to RA carries the client's one User-Agent.</summary>
public class RaUserAgentHandlerTests : IDisposable
{
    private readonly RaUserAgent _userAgent;
    private readonly RecordingHandler _network;
    private readonly HttpClient _http;

    public RaUserAgentHandlerTests()
    {
        _userAgent = new RaUserAgent();
        _network = new RecordingHandler();
        _http = new HttpClient(new RaUserAgentHandler(_userAgent) { InnerHandler = _network });
    }

    public void Dispose() => _http.Dispose();

    [Fact]
    public async Task GivenAStubReportedItsVersion_WhenARequestGoesOut_ThenItCarriesTheUserAgentWithTheCorePart()
    {
        // Arrange
        _userAgent.SetStubVersion("0.1.0");

        // Act
        using var _ = await _http.GetAsync("https://media.retroachievements.org/Badge/1.png",
            TestContext.Current.CancellationToken);

        // Assert
        _network.UserAgents.ShouldHaveSingleItem().ShouldBe(_userAgent.Current);
        _network.UserAgents[0].ShouldContain($" {RcClient.CoreName}/0.1.0 ");
    }

    [Fact]
    public async Task GivenARequestWithAUserAgentOfItsOwn_WhenItGoesOut_ThenItCarriesTheClientsInstead()
    {
        // Arrange
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://retroachievements.org/dorequest.php");
        request.Headers.TryAddWithoutValidation("User-Agent", "curl/8.0");

        // Act
        using var _ = await _http.SendAsync(request, TestContext.Current.CancellationToken);

        // Assert
        _network.UserAgents.ShouldHaveSingleItem().ShouldBe(RcClient.ClientUserAgent);
    }
}
