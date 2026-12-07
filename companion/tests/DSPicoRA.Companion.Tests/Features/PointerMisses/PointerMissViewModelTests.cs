using DSPicoRA.Companion.Features.PointerMisses;

namespace DSPicoRA.Companion.Tests.Features.PointerMisses;

/// <summary>The warning after lasting misses: the details to copy into the GitHub issue, where in the game first.</summary>
public class PointerMissViewModelTests
{
    [Fact]
    public void GivenAReportWithRichPresence_WhenTheWarningOpens_ThenTheDetailsStartWithWhereInTheGame()
    {
        // Arrange
        var vm = new PointerMissViewModel();
        var report = CreateReport("Story Mode · Wiggler's Garden · turn 7 of 20", [(0x0008110, 1)]);

        // Act
        vm.Show(report);

        // Assert
        vm.ShowDialog.ShouldBeTrue();
        vm.Details.Split('\n').ShouldBe(
        [
            "Where in the game: Story Mode · Wiggler's Garden · turn 7 of 20",
            "When: 12 min after the game loaded",
            "Game: Mario Party DS (RetroAchievements game 11730)",
            "ROM hash: 9aad4afbb09bc873ae819bb74f238986",
            "Mode: Casual",
            "Missed reads: 0x0008110:1",
            "Versions: DSPicoRA/0.1.0 dspicora-stub/0.1.0 rcheevos/12.5.0",
        ]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public void GivenASetWithoutRichPresence_WhenTheWarningOpens_ThenTheDetailsAskWhereThePlayerWas(string? richPresence)
    {
        // Arrange
        var vm = new PointerMissViewModel();

        // Act
        vm.Show(CreateReport(richPresence, [(0x0008110, 1)]));

        // Assert
        vm.Details.Split('\n')[0].ShouldBe("Where in the game: (this set has no rich presence; please describe it)");
    }

    [Fact]
    public void GivenMoreMissedReadsThanTheDetailsList_WhenTheWarningOpens_ThenTheRestAreCounted()
    {
        // Arrange
        var vm = new PointerMissViewModel();
        var reads = Enumerable.Range(0, PointerMissReport.ListedReads + 3).Select(i => ((uint)(0x8000 + 4 * i), 4)).ToList();

        // Act
        vm.Show(CreateReport("Title screen", reads));

        // Assert
        vm.Details.ShouldContain("Missed reads: 0x0008000:4, 0x0008004:4, 0x0008008:4, 0x000800C:4, 0x0008010:4, " +
                                 "0x0008014:4, 0x0008018:4, 0x000801C:4 and 3 more\n");
    }

    [Theory]
    [InlineData(20, "less than a minute")]
    [InlineData(60, "1 min")]
    [InlineData(3900, "1 h 5 min")]
    public void GivenTheSetLoadedAWhileAgo_WhenTheWarningOpens_ThenTheDetailsSayHowLong(int seconds, string after)
    {
        // Arrange
        var vm = new PointerMissViewModel();
        var report = CreateReport("Title screen", [(0x0008110, 1)]) with { AfterLoad = TimeSpan.FromSeconds(seconds) };

        // Act
        vm.Show(report);

        // Assert
        vm.Details.ShouldContain($"When: {after} after the game loaded\n");
    }

    [Fact]
    public void GivenTheWarningIsOpen_WhenCloseIsClicked_ThenItCloses()
    {
        // Arrange
        var vm = new PointerMissViewModel();
        vm.Show(CreateReport("Title screen", [(0x0008110, 1)]));

        // Act
        vm.CloseCommand.Execute(null);

        // Assert
        vm.ShowDialog.ShouldBeFalse();
    }

    private static PointerMissReport CreateReport(string? richPresence, IReadOnlyList<(uint Address, int Bytes)> reads) =>
        new("Mario Party DS", 11730, "9aad4afbb09bc873ae819bb74f238986", richPresence,
            TimeSpan.FromMinutes(12), false, reads, "DSPicoRA/0.1.0 dspicora-stub/0.1.0 rcheevos/12.5.0");
}
