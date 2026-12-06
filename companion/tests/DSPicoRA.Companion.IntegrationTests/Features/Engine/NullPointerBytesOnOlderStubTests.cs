using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Engine;

/// <summary>
/// A stub without masked bases (<see cref="TestSets.ResetBehindNullPointer"/>): it sends zeros behind a null pointer, so
/// the companion reads the bytes there once when the game loads. A read behind a pointer that is 0 then sees the game's
/// own bytes, as on an emulator, not 0.
/// </summary>
public class NullPointerBytesOnOlderStubTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public NullPointerBytesOnOlderStubTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.ResetBehindNullPointer(_server.Url))
            .GivenUnlockAccepted(601)
            .GivenUnlockAccepted(602)
            .GivenUnlockAccepted(603);
        _app = new CompanionHarness(_server, maskedBases: false);
        // the game's code at 0x02000010 and 0x02000020; the pointers at 0x02000060 and 0x02000064 stay 0
        _app.Ds.Write8(0x02000010, 0x2A);
        _app.Ds.Write32(0x02000020, 0xE59F1000);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenAResetBehindANullPointer_WhenTheGameMeetsTheCondition_ThenItUnlocksAsOnAnEmulator()
    {
        // Arrange
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();

        // Act
        _app.Ds.Write8(0x02000050, 1);

        // Assert
        await _app.WaitForUnlockRequest(601, hardcore: false);
    }

    [AvaloniaFact]
    public async Task GivenASecondPointerBehindANullOne_WhenTheGameMeetsTheCondition_ThenItReadsAsNullAndItUnlocks()
    {
        // Arrange: the second pointer would be the code word 0xE59F1000; read once, it counts as null
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();

        // Act
        _app.Ds.Write8(0x02000050, 1);

        // Assert
        await _app.WaitForUnlockRequest(602, hardcore: false);
        _app.Log.ShouldNotContain(line => line.Contains("Learned read"));
    }

    [AvaloniaFact]
    public async Task GivenANewGame_WhenItLoads_ThenTheBytesBehindNullPointersAreReadBeforeTheWatchList()
    {
        // Arrange: (constructor)

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitForRunningGame();
        var log = _app.Log.ToList();
        int read = log.FindIndex(l => l.Contains("Memory behind null pointers read"));
        read.ShouldBeGreaterThanOrEqualTo(0, string.Join("\n", log));
        log.FindLastIndex(l => l.Contains("The DS uses the watch list")).ShouldBeGreaterThan(read);
    }
}
