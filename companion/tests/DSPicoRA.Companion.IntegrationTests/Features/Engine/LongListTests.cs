using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;
using DSPicoRA.Companion.Shared.Protocol;

namespace DSPicoRA.Companion.IntegrationTests.Features.Engine;

/// <summary>
/// A set that needs more than one watch block (63 entries) and more than one packet's payload, on a stub with long
/// lists: the list goes out in several RAW2 blocks and comes back in groups, group 0 every frame, the others in turn.
/// </summary>
public class LongListTests : IDisposable
{
    private const int Reads = 200;
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public LongListTests()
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
    public async Task GivenASetWith200FourByteChainReads_WhenTheGameLoads_ThenItsPlanIsALongListInSeveralGroups()
    {
        // Arrange: 200 reads of 4 bytes behind one pointer: 201 entries, 804 bytes (constructor)

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitForRunningGame();
        var plan = _app.Status!.Plan.ShouldNotBeNull();
        plan.IsLong.ShouldBeTrue();
        plan.Entries.Count.ShouldBeGreaterThan(RaProtocol.WatchMaxEntries);
        plan.GroupCount.ShouldBeGreaterThan(1);
        plan.FitsList.ShouldBeTrue();
        await _app.WaitForFrames(10);
    }

    [AvaloniaFact]
    public async Task GivenAWindowWithTimeForOneMoreGroup_WhenEveryReadMatches_ThenTheAchievementUnlocks()
    {
        // Arrange
        _app.Ds.GroupsPerTick = 1;
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();

        // Act
        for (uint i = 1; i <= Reads; i++)
            _app.Ds.Write32(0x02100000 + 16 * i, 1);

        // Assert
        await _app.WaitForUnlockRequest(401, hardcore: false);
    }

    [AvaloniaFact]
    public async Task GivenTheGameIsRunning_WhenAllButTheLastReadMatch_ThenTheAchievementStaysLocked()
    {
        // Arrange
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();

        // Act
        for (uint i = 1; i < Reads; i++)
            _app.Ds.Write32(0x02100000 + 16 * i, 1);

        // Assert
        await _app.WaitForFrames(30);
        _server.Calls("awardachievement").ShouldBeEmpty();
    }
}
