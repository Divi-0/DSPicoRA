using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using DSPicoRA.Companion.Features.Engine;
using DSPicoRA.Companion.Features.Settings;
using DSPicoRA.Companion.Shell;
using Microsoft.Extensions.DependencyInjection;

namespace DSPicoRA.Companion;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            StartDesktop(desktop);
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// The app's start: services, log file, main window, engine. A derived app can start differently from the same
    /// steps (for example fill the window with sample data instead of starting the engine).
    /// </summary>
    protected virtual void StartDesktop(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var services = BuildServices(desktop);
        var engine = services.GetRequiredService<CompanionEngine>();
        WriteLogFile(engine);
        OpenMainWindow(desktop, services);
        engine.Start();
    }

    /// <summary>The services from the saved settings, disposed at shutdown (the engine, the notification sound and the HTTP handlers).</summary>
    protected static ServiceProvider BuildServices(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var services = new ServiceCollection()
            .AddCompanion(CompanionSettings.Load())
            .BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });
        desktop.ShutdownRequested += (_, _) => services.Dispose();
        return services;
    }

    /// <summary>The log also goes to a file (%LOCALAPPDATA%\DSPicoRA\companion.log), for bug reports.</summary>
    protected static void WriteLogFile(CompanionEngine engine)
    {
        var logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DSPicoRA");
        Directory.CreateDirectory(logDir);
        var logFile = new StreamWriter(Path.Combine(logDir, "companion.log"), append: true) { AutoFlush = true };
        engine.LogLine += line => { lock (logFile) logFile.WriteLine(line); };
    }

    protected static MainWindow OpenMainWindow(IClassicDesktopStyleApplicationLifetime desktop, IServiceProvider services)
    {
        var window = new MainWindow { DataContext = services.GetRequiredService<MainWindowViewModel>() };
        desktop.MainWindow = window;
        // the app ends with its window: popups still on screen (a refusal stays until clicked) don't keep it running
        desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
        return window;
    }
}
