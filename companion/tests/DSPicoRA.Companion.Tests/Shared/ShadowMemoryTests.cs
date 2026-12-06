using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.Tests.Shared;

/// <summary>Bytes read once per game (<see cref="ShadowMemory.Fix"/>): known under every plan of that game.</summary>
public class ShadowMemoryTests
{
    [Fact]
    public void GivenBytesReadOnceForTheGame_WhenANewPlanForgetsWhatItKnew_ThenTheyStillReadAsKnown()
    {
        // Arrange
        var shadow = new ShadowMemory();
        shadow.Write(0x10, [0x2A]);
        shadow.Fix(0x10, 1);

        // Act
        shadow.ResetKnown();

        // Assert
        shadow.Tracking = true;
        var value = new byte[1];
        shadow.Read(0x10, value).ShouldBe(ShadowMemory.ReadResult.Ok);
        value[0].ShouldBe((byte)0x2A);
    }

    [Theory]
    [InlineData(4, new byte[] { 0, 0, 0, 0 })]
    [InlineData(2, new byte[] { 0x00, 0x10 })]
    public void GivenFourBytesReadOnceForTheGame_WhenRcheevosReadsThemAtOnce_ThenOnlyAPointerSizedReadComesAsZero(
        int size, byte[] expected)
    {
        // Arrange: a word of the game's code, as a 32-bit pointer behind a null one would read it
        var shadow = new ShadowMemory { Tracking = true };
        shadow.Write(0x20, [0x00, 0x10, 0x9F, 0xE5]);
        shadow.Fix(0x20, 4);
        shadow.ResetKnown();
        shadow.Tracking = true;
        var value = new byte[size];

        // Act
        var result = shadow.Read(0x20, value);

        // Assert
        result.ShouldBe(ShadowMemory.ReadResult.Ok);
        value.ShouldBe(expected);
    }

    [Fact]
    public void GivenBytesReadOnceForTheGame_WhenAnotherGameLoads_ThenTheyAreUnknownAgain()
    {
        // Arrange
        var shadow = new ShadowMemory();
        shadow.Write(0x10, [0x2A]);
        shadow.Fix(0x10, 1);
        shadow.ResetKnown();

        // Act
        shadow.ResetFixed();

        // Assert
        shadow.Tracking = true;
        shadow.Read(0x10, new byte[1]).ShouldBe(ShadowMemory.ReadResult.Unknown);
    }
}
