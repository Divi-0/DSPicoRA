using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Engine;

/// <summary>
/// Pointers that are still null, with a stub that resolves them with their masks (<see cref="TestSets.ResetBehindNullPointer"/>):
/// it reads behind a null pointer itself, every frame, where an emulator reads (the start of main RAM, the game's own
/// code), and follows a second pointer read from there the way an emulator does.
/// </summary>
public class NullPointerBytesTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public NullPointerBytesTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.ResetBehindNullPointer(_server.Url))
            .GivenUnlockAccepted(601)
            .GivenUnlockAccepted(602)
            .GivenUnlockAccepted(603);
        _app = new CompanionHarness(_server);
        // the game's code at 0x02000010, 0x02000020 and 0x02000024 (that one looks like a pointer to 0x02000300);
        // the pointers at 0x02000060, 0x02000064 and 0x02000068 stay 0
        _app.Ds.Write8(0x02000010, 0x2A);
        _app.Ds.Write32(0x02000020, 0xE59F1000);
        _app.Ds.Write32(0x02000024, 0x02000300);
        _app.Ds.Write8(0x02000310, 0x2A);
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
    public async Task GivenTheByteBehindANullPointerChangesAfterTheGameLoaded_WhenTheGameMeetsTheCondition_ThenItUnlocks()
    {
        // Arrange: the byte is 0 when the game loads (the reset holds), the game writes it later
        _app.Ds.Write8(0x02000010, 0);
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();
        _app.Ds.Write8(0x02000010, 0x2A);

        // Act
        _app.Ds.Write8(0x02000050, 1);

        // Assert
        await _app.WaitForUnlockRequest(601, hardcore: false);
    }

    [AvaloniaFact]
    public async Task GivenASecondPointerFromTheGamesCode_WhenTheGameMeetsTheCondition_ThenOnlyTheMaskedOneLeadsBackIntoRam()
    {
        // Arrange: 602 reads 0xE59F1000 as 32 bits (outside the map: 0, so its reset holds); 603 masks 0x02000300 to
        // RA 0x300, and the byte at RA 0x310 isn't 0
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();

        // Act
        _app.Ds.Write8(0x02000050, 1);

        // Assert
        await _app.WaitForUnlockRequest(603, hardcore: false);
        await _app.WaitForFrames(10);
        _server.UnlockModes(602).ShouldBeEmpty();
        _app.Log.ShouldNotContain(line => line.Contains("Learned read"));
    }

    [AvaloniaFact]
    public async Task GivenAStubWithMaskedBases_WhenTheGameLoads_ThenNothingIsReadAheadOfTheWatchList()
    {
        // Arrange: (constructor)

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitForRunningGame();
        _app.Log.ShouldNotContain(line => line.Contains("null pointers"));
    }
}
