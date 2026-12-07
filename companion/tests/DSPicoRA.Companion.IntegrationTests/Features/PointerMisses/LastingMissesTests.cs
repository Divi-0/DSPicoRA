using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using DSPicoRA.Companion.Features.PointerMisses;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.PointerMisses;

/// <summary>
/// rcheevos keeps reading memory the DS doesn't send, behind a pointer the plan can't follow
/// (<see cref="TestSets.UnfollowedPointer"/>): the window warns once per game start and asks for a report on GitHub,
/// with where in the game it happened (the rich presence) and the reads that missed.
/// </summary>
public class LastingMissesTests : IDisposable
{
    private const uint Pointer = 0x02001000;

    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public LastingMissesTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.UnfollowedPointer(_server.Url));
        _app = new CompanionHarness(_server);
        _app.Ds.Write16(0x02000200, 12); // rich presence "Coins 12"
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenAPointerThePlanDoesntFollow_WhenItsReadsKeepMissing_ThenTheWarningSaysWhereInTheGame()
    {
        // Arrange
        await LogInAndWaitForTheGameAsync();

        // Act: (0x8000 ^ 0x100) + 0x10
        _app.Ds.Write32(Pointer, 0x00008000);

        // Assert
        await _app.WaitForText(PointerMissViewModel.DialogTitle);
        string details = _app.ViewModel.PointerMisses.Details;
        details.ShouldStartWith("Where in the game: Coins 12\n");
        details.ShouldContain("Game: Xor Game (RetroAchievements game 18675)");
        details.ShouldContain($"ROM hash: {CompanionHarness.Hash}");
        details.ShouldContain("Missed reads: 0x0008110:1");
        _app.ShowsText(details).ShouldBeTrue();
        _app.Window.FindControl<HyperlinkButton>("IssuesLink")!.NavigateUri.ShouldBe(PointerMissViewModel.IssuesPage);
        _app.Button("Close").IsFocused.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task GivenTheWarning_WhenTheDetailsAreMarkedWithTheMouseAndCopied_ThenTheClipboardHoldsThem()
    {
        // Arrange
        await LogInAndWaitForTheGameAsync();
        _app.Ds.Write32(Pointer, 0x00008000);
        await _app.WaitForText(PointerMissViewModel.DialogTitle);
        var details = _app.Window.FindControl<SelectableTextBlock>("PointerMissDetails")!;
        MarkWithTheMouse(details);

        // Act
        _app.Window.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.Control);
        _app.Pump();

        // Assert
        (await _app.Window.Clipboard!.TryGetTextAsync()).ShouldBe(_app.ViewModel.PointerMisses.Details);
    }

    [AvaloniaFact]
    public async Task GivenTheWarningWasClosed_WhenAnotherReadKeepsMissing_ThenItDoesntComeBackThisGameStart()
    {
        // Arrange
        await LogInAndWaitForTheGameAsync();
        await ShowAndCloseTheWarningAsync(0x00008000);

        // Act: (0x9000 ^ 0x100) + 0x10, after the engine learned the first read
        _app.Ds.Write32(Pointer, 0x00009000);

        // Assert
        await _app.WaitFor(() => _app.Log.Any(line => line.Contains("Learned read 0x0009110:1")), "the second read to be learned");
        _app.ShowsText(PointerMissViewModel.DialogTitle).ShouldBeFalse();
        _app.Log.Count(line => line.Contains("kept missing")).ShouldBe(1);
    }

    [AvaloniaFact]
    public async Task GivenTheWarningWasClosed_WhenTheGameIsRestartedAndAReadKeepsMissing_ThenTheWarningShowsAgain()
    {
        // Arrange
        await LogInAndWaitForTheGameAsync();
        await ShowAndCloseTheWarningAsync(0x00008000);
        _app.Ds.Restart();
        await _app.WaitFor(() => _app.Log.Any(line => line.Contains("console restarted")), "the restart");
        await _app.WaitForRunningGame();

        // Act
        _app.Ds.Write32(Pointer, 0x00009000);

        // Assert
        await _app.WaitForText(PointerMissViewModel.DialogTitle);
        _app.ViewModel.PointerMisses.Details.ShouldContain("Missed reads: 0x0009110:1");
    }

    private async Task LogInAndWaitForTheGameAsync()
    {
        _app.LogInThroughTheForm("tester", "secret");
        await _app.WaitForRunningGame();
    }

    /// <summary>Drags the mouse from the text's first corner to its last, as a user marks it.</summary>
    private void MarkWithTheMouse(Control text)
    {
        var start = text.TranslatePoint(new Point(1, 1), _app.Window)!.Value;
        var end = text.TranslatePoint(new Point(text.Bounds.Width - 1, text.Bounds.Height - 1), _app.Window)!.Value;
        _app.Window.MouseMove(start);
        _app.Window.MouseDown(start, MouseButton.Left);
        _app.Window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        _app.Window.MouseUp(end, MouseButton.Left);
        _app.Pump();
    }

    private async Task ShowAndCloseTheWarningAsync(uint pointer)
    {
        _app.Ds.Write32(Pointer, pointer);
        await _app.WaitForText(PointerMissViewModel.DialogTitle);
        _app.Click(_app.Button("Close"));
        await _app.WaitFor(() => !_app.ShowsText(PointerMissViewModel.DialogTitle), "the warning to close");
    }
}
