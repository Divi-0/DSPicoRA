using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Engine;

/// <summary>
/// A stub with delta packets: groups over 96 bytes come as the words that changed since their last packet. The
/// companion rebuilds the payloads, and when a packet goes missing it asks the DS for full packets.
/// </summary>
public class DeltaPacketTests : IDisposable
{
    private const int Reads = 200;
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public DeltaPacketTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.ManyChainReads(_server.Url, Reads, size: 'X'))
            .GivenUnlockAccepted(401);
        _app = new CompanionHarness(_server);
        // the pointer at 0x02001000 leads to the struct at 0x02100000
        _app.Ds.Write32(0x02001000, 0x02100000);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenAStubWithDeltaPackets_WhenEveryReadMatches_ThenTheAchievementUnlocksFromDeltas()
    {
        // Arrange
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();
        await _app.WaitFor(() => _app.Ds.DeltaPackets > 0, "delta packets");

        // Act
        for (uint i = 1; i <= Reads; i++)
            _app.Ds.Write32(0x02100000 + 16 * i, 1);

        // Assert
        await _app.WaitForUnlockRequest(401, hardcore: false);
        _app.Ds.KeyframeTunes.ShouldBe(0);
    }

    [AvaloniaFact]
    public async Task GivenPacketsGoMissing_WhenEveryReadMatches_ThenTheCompanionAsksForFullPacketsAndStillUnlocks()
    {
        // Arrange
        _app.Ds.DropEvery = 7;
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();

        // Act
        for (uint i = 1; i <= Reads; i++)
            _app.Ds.Write32(0x02100000 + 16 * i, 1);

        // Assert
        await _app.WaitForUnlockRequest(401, hardcore: false);
        _app.Ds.KeyframeTunes.ShouldBeGreaterThan(0);
    }

    [AvaloniaFact]
    public async Task GivenPacketsGoMissing_WhenAllButTheLastReadMatch_ThenTheAchievementStaysLocked()
    {
        // Arrange
        _app.Ds.DropEvery = 7;
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();

        // Act
        for (uint i = 1; i < Reads; i++)
            _app.Ds.Write32(0x02100000 + 16 * i, 1);

        // Assert
        await _app.WaitForFrames(60);
        _server.Calls("awardachievement").ShouldBeEmpty();
        _app.Ds.DeltaPackets.ShouldBeGreaterThan(0);
    }
}
