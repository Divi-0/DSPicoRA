using Avalonia;
using Avalonia.Headless;
using DSPicoRA.Companion.IntegrationTests;

[assembly: AvaloniaTestApplication(typeof(TestAppBuilder))]
// one test at a time: every test drives its own window and engine, but they share the headless UI thread, and
// rcheevos keeps its server host in a process-wide setting
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace DSPicoRA.Companion.IntegrationTests;

/// <summary>
/// The app as the user gets it (App.axaml: theme, styles, resources), on Avalonia's headless platform. Skia renders the
/// frames, so a failing wait can save what the window showed. Without a desktop lifetime App creates no engine or
/// window of its own: each test builds them through <see cref="Support.CompanionHarness"/>.
/// </summary>
public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
