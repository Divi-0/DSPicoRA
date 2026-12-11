using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Engine;

/// <summary>
/// A pointer read with 16 bits (<see cref="TestSets.SixteenBitPointer"/>, as Pokémon HeartGold reads [0xBA8] in some
/// achievements): rcheevos adds the pointer's low half, and the stub follows it with a 16-bit masked base. On hardware
/// these reads missed in the intro, and the learned plain reads were wrong once the pointer moved.
/// </summary>
public class SixteenBitPointerTests : IDisposable
{
    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public SixteenBitPointerTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.SixteenBitPointer(_server.Url))
            .GivenUnlockAccepted(901);
        _app = new CompanionHarness(_server);
        // the pointer's low half is 0x1860 (HeartGold's intro), so the 16 bits read are at 0x1860 + 0x1D129C = 0x1D2AFC
        _app.Ds.Write32(0x02000BA8, 0x02261860);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenAStubWithMaskedBases_WhenTheGameLoads_ThenNothingIsUnsupported()
    {
        // Arrange: (constructor)

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitForRunningGame();
        _app.Status!.Plan.ShouldNotBeNull().Unsupported.ShouldBeEmpty();
    }

    [AvaloniaFact]
    public async Task GivenTheValueBehindThePointersLowHalf_WhenItMatches_ThenTheAchievementUnlocksWithoutMisses()
    {
        // Arrange
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();

        // Act
        _app.Ds.Write16(0x021D2AFC, 1234);

        // Assert
        await _app.WaitForUnlockRequest(901, hardcore: false);
        (await _app.Engine.GetStatusAsync()).Stats.Misses.ShouldBe(0, string.Join("\n", _app.Log));
    }

    [AvaloniaFact]
    public async Task GivenTheValueMatchesAtANewPlace_WhenThePointerMoves_ThenTheAchievementUnlocks()
    {
        // Arrange: low half 0x1A00 leads to 0x1A00 + 0x1D129C = 0x1D2C9C
        _app.Ds.Write16(0x021D2C9C, 1234);
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();

        // Act
        _app.Ds.Write32(0x02000BA8, 0x02261A00);

        // Assert
        await _app.WaitForUnlockRequest(901, hardcore: false);
    }
}
