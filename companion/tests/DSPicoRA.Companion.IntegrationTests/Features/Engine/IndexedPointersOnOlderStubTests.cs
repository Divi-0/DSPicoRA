using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Engine;

/// <summary>
/// <see cref="TestSets.IndexedPointers"/> on a stub with long lists but without indexed pointers: the table reads stay
/// unsupported, the chains through <c>{recall}</c> still work.
/// </summary>
public class IndexedPointersOnOlderStubTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public IndexedPointersOnOlderStubTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.IndexedPointers(_server.Url))
            .GivenUnlockAccepted(502);
        _app = new CompanionHarness(_server, indexedPointers: false);
        _app.Ds.Write32(0x02001000, 0x02002000);
        _app.Ds.Write32(0x0200200C, 0x02005000);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenAStubWithoutIndexedPointers_WhenTheGameLoads_ThenOnlyTheTwoReadsBehindTheTableAreUnsupported()
    {
        // Arrange: (constructor)

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert: the table entry's pointer and the byte behind it
        await _app.WaitForRunningGame();
        var plan = _app.Status!.Plan.ShouldNotBeNull();
        plan.Unsupported.Count.ShouldBe(2, string.Join("\n", plan.Unsupported));
        plan.Entries.ShouldNotContain(e => e.AddsIndex || e.KeepsIndex);
    }

    [AvaloniaFact]
    public async Task GivenAStubWithoutIndexedPointers_WhenTheValueBehindTheRecallChainMatches_ThenTheAchievementUnlocks()
    {
        // Arrange
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();

        // Act
        _app.Ds.Write8(0x02005020, 9);

        // Assert
        await _app.WaitForUnlockRequest(502, hardcore: false);
    }
}
