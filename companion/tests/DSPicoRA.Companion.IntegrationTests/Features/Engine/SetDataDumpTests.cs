#if DEBUG
using Avalonia.Headless.XUnit;
using DSPicoRA.Companion.IntegrationTests.Support;

namespace DSPicoRA.Companion.IntegrationTests.Features.Engine;

/// <summary>
/// Debug builds save each loaded set's data (the achievements' logic) under %LOCALAPPDATA%\DSPicoRA\debug. It goes
/// through the app's file system, so a test run writes into the harness's MockFileSystem and leaves the real folder alone.
/// </summary>
public class SetDataDumpTests : IDisposable
{
    private static readonly string DebugFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DSPicoRA", "debug");

    private readonly RaServerMock _server;
    private readonly CompanionHarness _app;

    public SetDataDumpTests()
    {
        _server = new RaServerMock();
        _server
            .GivenLogin("tester", "secret")
            .GivenGame(CompanionHarness.Hash, TestSets.TwoAchievements(_server.Url));
        _app = new CompanionHarness(_server);
    }

    public void Dispose()
    {
        _app.Dispose();
        _server.Dispose();
    }

    [AvaloniaFact]
    public async Task GivenADebugBuild_WhenASetLoads_ThenItsDataIsSavedThroughTheAppsFileSystem()
    {
        // Arrange: the DS runs the game, the server has its set (constructor)

        // Act
        _app.LogInThroughTheForm("tester", "secret");

        // Assert
        await _app.WaitForRunningGame();
        _app.FileSystem.Directory.GetFiles(DebugFolder, "achievementsets-*.json").ShouldHaveSingleItem();
    }
}
#endif
