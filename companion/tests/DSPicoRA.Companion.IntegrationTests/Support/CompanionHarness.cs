using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Abstractions;
using System.IO.Abstractions.TestingHelpers;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DSPicoRA.Companion.Features.Connection;
using DSPicoRA.Companion.Features.Engine;
using DSPicoRA.Companion.Features.Notifications;
using DSPicoRA.Companion.Features.Settings;
using DSPicoRA.Companion.Shared.Logging;
using DSPicoRA.Companion.Shared.Secrets;
using DSPicoRA.Companion.Shell;
using Microsoft.Extensions.DependencyInjection;

namespace DSPicoRA.Companion.IntegrationTests.Support;

/// <summary>
/// One companion as App.axaml.cs wires it up (its services from <see cref="CompanionServices.AddCompanion"/>: engine,
/// typed HTTP clients, main window view model; then the main window), with a simulated DS on a 60 Hz timer in place of
/// the serial port and the RA host pointed at <see cref="RaServerMock"/>. Settings live in a
/// <see cref="MockFileSystem"/>. Create it in the test class's constructor (Avalonia.Headless.XUnit runs that on the headless UI thread,
/// which the window belongs to, as it does the <c>[AvaloniaFact]</c> itself).
/// </summary>
public sealed class CompanionHarness : IDisposable
{
    public const string Hash = "1b828754cdf0d8a78ed23fa68f7e46dc";

    private static readonly string SettingsPath = MockUnixSupport.Path(@"C:\DSPicoRA\settings.json");
    private readonly ServiceProvider _services;
    private readonly ManualResetEventSlim _portGate = new();

    /// <summary>The file system of the settings file and the badge cache: in memory, so no test touches the disk or sees
/// another's settings or badges.</summary>
    public MockFileSystem FileSystem { get; } = new();

    public RaServerMock Server { get; }
    /// <summary>The credential store "Keep me logged in" writes to.</summary>
    public InMemorySecretStore SecretStore { get; }
    public SimulatedDs Ds { get; }
    public CompanionSettings Settings { get; }
    public CompanionEngine Engine { get; }
    public MainWindowViewModel ViewModel { get; }
    public MainWindow Window { get; }
    /// <summary>The app's log lines so far (every ILogger, as the Logs page shows them).</summary>
    public ConcurrentQueue<string> Log { get; } = new();
    /// <summary>The popups the window was asked to show (kept off the headless screen), and each change to an unlock's
    /// popup after RetroAchievements answered, in order.</summary>
    public List<ToastModel> Toasts { get; } = [];

    private volatile EngineStatus? _status;
    /// <summary>The engine's latest status (it publishes one at least every 500 ms, and on every change of state).</summary>
    public EngineStatus? Status => _status;

    /// <summary>The settings file's text as the app last saved it.</summary>
    public string SavedSettingsText => FileSystem.File.ReadAllText(SettingsPath);

    /// <summary>The settings as the app would load them on its next start.</summary>
    public CompanionSettings LoadSavedSettings() => CompanionSettings.Load(SettingsPath, FileSystem);

    /// <summary>The credential store key of <paramref name="user"/>'s login on the mock server.</summary>
    public SecretKey LoginKey(string user) => new(Server.Url, user);

    /// <summary>The settings file and the app's log so far, for checks that the token is in neither.</summary>
    public string SettingsAndLogText => SavedSettingsText + "\n" + string.Join("\n", Log);

    /// <param name="hardcore">The mode in the settings file; null leaves the app's default (CompanionSettings.DefaultHardcore:
    /// Casual until RA approves hardcore).</param>
    /// <param name="connectAppFirst">The DS runs the Connect App (dspicora.nds) first; <see cref="SimulatedDs.HandOver"/>
    /// starts the game.</param>
    /// <param name="beforeStart">Prepares the DS before its first frame (a game already running, say).</param>
    /// <param name="hardcoreNoticeSeen">The note before the first switch to Hardcore (its unlocks don't count yet) was
    /// already answered, so the switch switches at once; false shows it (HardcoreNoticeTests).</param>
    /// <param name="portOpen">How opening the port goes: it works; it hangs until <see cref="LetThePortOpen"/>, as on
    /// hardware when the DS is off but the cart stays on USB; or it fails, as when the port is gone (PortOpenHangsTests, PortOpenFailsTests).</param>
    /// <param name="longLists">The DS runs a stub with RAW2 lists (the current one); false: an older stub that takes one
    /// 63-entry block.</param>
    /// <param name="indexedPointers">With <paramref name="longLists"/>: the stub follows indexed pointers (the current one).</param>
    /// <param name="maskedBases">The stub resolves pointers with their masks (the current one); false: an older stub,
    /// for which the companion reads the bytes behind null pointers once per game.</param>
    /// <param name="portName">The port set by hand in Settings; null: auto-detection (the engine still gets COM3 either way).</param>
    /// <param name="backlog">The stub sends group 0 of the VBlanks it couldn't send later (the current one); false: an
    /// older stub, which skips them.</param>
    /// <param name="secretStore">The OS credential store; null: an empty <see cref="InMemorySecretStore"/>. Never the
    /// real one.</param>
    /// <param name="savedLogin">"Keep me logged in" from an earlier run: the settings have the user and the choice, the
    /// store has the token for the server's host.</param>
    public CompanionHarness(RaServerMock server, bool? hardcore = false, bool connectAppFirst = false,
        Action<SimulatedDs>? beforeStart = null, bool hardcoreNoticeSeen = true, PortOpen portOpen = PortOpen.Works,
        bool longLists = true, bool indexedPointers = true, string? portName = null, bool maskedBases = true,
        bool backlog = true, InMemorySecretStore? secretStore = null, (string User, string Token)? savedLogin = null)
    {
        if (portOpen != PortOpen.Hangs)
            _portGate.Set();
        Server = server;
        SecretStore = secretStore ?? new InMemorySecretStore();
        Settings = CompanionSettings.Load(SettingsPath, FileSystem);
        Settings.Host = server.Url;
        if (hardcore is { } mode)
            Settings.Hardcore = mode;
        Settings.HardcoreNoticeSeen = hardcoreNoticeSeen;
        Settings.PlaySound = false;
        Settings.PortName = portName;
        if (savedLogin is var (user, token))
        {
            Settings.Username = user;
            Settings.KeepLoggedIn = true;
            Settings.LoginSaved = true;
            SecretStore.Write(LoginKey(user), token);
        }
        Settings.Save();

        Ds = new SimulatedDs("A2LP", Convert.FromHexString(Hash), connectAppFirst, longLists, indexedPointers,
                             maskedBases: maskedBases, backlog: backlog);
        Ds.Write16(0x02000200, 42); // the rich presence's coin counter
        beforeStart?.Invoke(Ds);
        _services = new ServiceCollection()
            .AddCompanion(Settings)
            // the badge cache saves to the same in-memory disk, not to the user's real one
            .AddSingleton<IFileSystem>(FileSystem)
            // and "Keep me logged in" to a store in memory, not to the user's credential store
            .AddSingleton<ISecretStore>(SecretStore)
            // the engine talks to the simulated DS (the last registration wins)
            .AddSingleton(sp => ActivatorUtilities.CreateInstance<CompanionEngine>(sp,
                (Func<string, IDsLink>)(port =>
                {
                    _portGate.Wait();
                    return portOpen == PortOpen.Fails
                        ? throw new FileNotFoundException($"Could not find file '{port}'.")
                        : new SimulatedPort(Ds);
                }), (Func<string?>)(() => "COM3")))
            .BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });
        Engine = _services.GetRequiredService<CompanionEngine>();
        _services.GetRequiredService<ILogFeed>().LineWritten += (_, line) => Log.Enqueue(line);
        Engine.StatusChanged += s => _status = s;

        ViewModel = _services.GetRequiredService<MainWindowViewModel>();
        Window = new MainWindow { DataContext = ViewModel, ShowToasts = false };
        ViewModel.ToastRequested += Toasts.Add;
        ViewModel.ToastUpdated += Toasts.Add; // an unlock's popup after RetroAchievements answered
        Window.Show();

        Engine.Start();
        Ds.Start();
        Pump();
    }

    /// <summary>A hanging port open (portOpenHangs) returns now.</summary>
    public void LetThePortOpen() => _portGate.Set();

    public void Dispose()
    {
        _portGate.Set(); // never leave an open blocked behind the test
        Window.Close();
        // an unlock still on its way: the window asks first (MainWindow.OnClosing); the test is over, close anyway
        if (Window.IsVisible)
            ViewModel.CloseAnywayCommand.Execute(null);
        Ds.Dispose();
        _services.Dispose(); // the engine and the notification sound
    }

    // ---------------- waiting

    /// <summary>Lets the UI thread run its queue (engine events arrive through it) and lays out and renders a frame.</summary>
    public void Pump()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>
    /// Waits until <paramref name="condition"/> holds while the DS keeps running. On a timeout it fails with the
    /// engine's log and saves the window as a PNG beside the test assembly (ui-failures/).
    /// </summary>
    public async Task WaitFor(Func<bool> condition, string what, int timeoutMs = 20000)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            Pump();
            if (condition())
                return;
            if (sw.ElapsedMilliseconds > timeoutMs)
                break;
            await Task.Delay(15);
        }
        string shot = SaveScreenshot(what);
        // the calls the server saw, grouped: "login2->200 x1, achievementsets->404 x3"
        string calls = string.Join(", ", Server.Calls().GroupBy(c => $"{c.R}->{c.Status}").Select(g => $"{g.Key} x{g.Count()}"));
        throw new ShouldAssertException($"Timed out after {timeoutMs} ms waiting for: {what}\nWindow: {shot}\n" +
                                        $"Requests: {calls}\nLog (last 60 lines):\n{string.Join("\n", Log.TakeLast(60))}");
    }

    public Task WaitForText(string text, int timeoutMs = 20000) =>
        WaitFor(() => ShowsText(text), $"the window to show \"{text}\"", timeoutMs);

    /// <summary>Waits for an engine status that satisfies <paramref name="condition"/>.</summary>
    public Task WaitForStatus(Func<EngineStatus, bool> condition, string what, int timeoutMs = 20000) =>
        WaitFor(() => _status is { } s && condition(s), what, timeoutMs);

    /// <summary>Waits until the game runs and the engine has evaluated a few frames of it.</summary>
    public Task WaitForRunningGame() =>
        WaitForStatus(s => s.State == EngineState.Running && s.Stats.FramesEvaluated > 5, "the game to run");

    /// <summary>Waits until the engine has evaluated <paramref name="frames"/> more frames.</summary>
    public async Task WaitForFrames(int frames)
    {
        long target = (await Engine.GetStatusAsync()).Stats.FramesEvaluated + frames;
        var sw = Stopwatch.StartNew();
        while ((await Engine.GetStatusAsync()).Stats.FramesEvaluated < target)
        {
            Pump();
            if (sw.ElapsedMilliseconds > 20000)
                throw new ShouldAssertException($"Timed out waiting for {frames} evaluated frames");
            await Task.Delay(15);
        }
    }

    /// <summary>Waits for the request that sends an unlock to the server in a mode (h=1 hardcore, h=0 Casual).</summary>
    public Task WaitForUnlockRequest(uint achievementId, bool hardcore) =>
        WaitFor(() => Server.UnlockModes(achievementId).Contains(hardcore ? "1" : "0"),
            $"the {(hardcore ? "hardcore" : "Casual")} unlock request for {achievementId}");

    private string SaveScreenshot(string what)
    {
        try
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "ui-failures");
            Directory.CreateDirectory(dir);
            var safe = new string(what.Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray());
            var file = Path.Combine(dir, $"{DateTime.Now:HHmmss}-{safe[..Math.Min(safe.Length, 60)]}.png");
            using var frame = Window.CaptureRenderedFrame();
            if (frame == null)
                return "(no frame)";
            frame.Save(file, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            return file;
        }
        catch (Exception ex)
        {
            return $"(screenshot failed: {ex.Message})";
        }
    }

    // ---------------- reading the window

    private IEnumerable<T> Visible<T>() where T : Visual =>
        Window.GetVisualDescendants().OfType<T>().Where(v => v.IsEffectivelyVisible);

    /// <summary>Text the user can see right now (a visible TextBlock with exactly this text).</summary>
    public bool ShowsText(string text) => Visible<TextBlock>().Any(t => t.Text == text);

    /// <summary>The visible texts that satisfy <paramref name="match"/>.</summary>
    public IReadOnlyList<string> TextsWhere(Func<string, bool> match) =>
        Visible<TextBlock>().Select(t => t.Text).OfType<string>().Where(match).ToList();

    /// <summary>A visible text box by its accessible name (AutomationProperties.Name in the XAML).</summary>
    public TextBox TextBox(string accessibleName) =>
        Visible<TextBox>().ShouldHaveSingleItem(t => AutomationProperties.GetName(t) == accessibleName);

    /// <summary>A visible button by its text.</summary>
    public Button Button(string content) =>
        Visible<Button>().ShouldHaveSingleItem(b => b.Content as string == content);

    /// <summary>A visible checkbox by its text.</summary>
    public CheckBox CheckBox(string content) =>
        Visible<CheckBox>().ShouldHaveSingleItem(c => c.Content as string == content);

    /// <summary>A visible toggle button by its accessible name (AutomationProperties.Name in the XAML).</summary>
    public ToggleButton ToggleButton(string accessibleName) =>
        Visible<ToggleButton>().ShouldHaveSingleItem(t => AutomationProperties.GetName(t) == accessibleName);

    /// <summary>A tab of the Achievements page's set selection, by its accessible name ("Bonus Stage, Bonus Subset").</summary>
    public Control SetTab(string accessibleName) =>
        Visible<StackPanel>().ShouldHaveSingleItem(p => p.Classes.Contains("settab") && AutomationProperties.GetName(p) == accessibleName);

    /// <summary>The mode control at the top of the window: two segments, Casual and Hardcore.</summary>
    public ListBox ModeControl =>
        Visible<ListBox>().ShouldHaveSingleItem(l => AutomationProperties.GetName(l) == "Mode");

    /// <summary>The mode control's Casual segment.</summary>
    public ListBoxItem CasualSegment => (ListBoxItem)ModeControl.Items[0]!;

    /// <summary>The mode control's Hardcore segment.</summary>
    public ListBoxItem HardcoreSegment => (ListBoxItem)ModeControl.Items[1]!;

    /// <summary>The chosen segment's label: "Casual", "Hardcore" or "Hardcore after restart".</summary>
    public string? ModeText => ((ModeControl.SelectedItem as ListBoxItem)?.Content as TextBlock)?.Text;

    // ---------------- input (the headless platform's mouse and keyboard, as a user would)

    public void Click(Control control)
    {
        var center = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), Window);
        center.ShouldNotBeNull($"{control} is not in the window");
        Window.MouseMove(center.Value);
        Window.MouseDown(center.Value, MouseButton.Left);
        Window.MouseUp(center.Value, MouseButton.Left);
        Pump();
    }

    public void Type(TextBox box, string text)
    {
        Click(box);
        box.IsFocused.ShouldBeTrue($"{AutomationProperties.GetName(box)} did not take the focus");
        Window.KeyTextInput(text);
        Pump();
    }

    /// <summary>Fills in the setup strip's login form and clicks "Log in".</summary>
    public void LogInThroughTheForm(string user, string password)
    {
        Type(TextBox("RetroAchievements username"), user);
        Type(TextBox("Password"), password);
        Click(Button("Log in"));
    }
}

/// <summary>How the harness's port open goes (CompanionHarness portOpen).</summary>
public enum PortOpen { Works, Hangs, Fails }

internal static class ShouldlyExtensions
{
    /// <summary>The one item that matches, failing with how many did otherwise.</summary>
    public static T ShouldHaveSingleItem<T>(this IEnumerable<T> items, Func<T, bool> match) =>
        items.Where(match).ToList().ShouldHaveSingleItem();
}
