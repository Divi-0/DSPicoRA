using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using DSPicoRA.Companion.Features.Achievements;
using DSPicoRA.Companion.Features.Mode;
using DSPicoRA.Companion.Features.Notifications;
using DSPicoRA.Companion.Shared;
using DSPicoRA.Companion.Shared.Rcheevos;

namespace DSPicoRA.Companion.Shell;

public partial class MainWindow : Window
{
    private readonly List<ToastWindow> _toasts = [];
    private bool _closed;

    private const double NarrowWidth = 900;

    public MainWindow()
    {
        InitializeComponent();
        // the system's "show animations" off: the busy arc stands still, the pages don't settle in (styles in App.axaml)
        Classes.Set("still", !SystemAnimations());
        // .narrow tightens the progress column and drops the status detail (styles in App.axaml)
        PropertyChanged += (_, e) =>
        {
            if (e.Property == BoundsProperty)
                Classes.Set("narrow", Bounds.Width < NarrowWidth);
        };
        Opened += (_, _) => Dispatcher.UIThread.Post(WarmUp, DispatcherPriority.ApplicationIdle);
        RestartDialog.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Escape && DataContext is MainWindowViewModel vm)
            {
                vm.Mode.ShowRestartDialog = false;
                e.Handled = true;
            }
        };
        HardcoreNotice.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Escape && DataContext is MainWindowViewModel vm)
            {
                vm.Mode.ShowHardcoreNotice = false;
                e.Handled = true;
            }
        };
        CloseDialog.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Escape && DataContext is MainWindowViewModel vm)
            {
                vm.ShowCloseDialog = false;
                e.Handled = true;
            }
        };
        PointerMissDialog.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Escape && DataContext is MainWindowViewModel vm)
            {
                vm.PointerMisses.ShowDialog = false;
                e.Handled = true;
            }
        };
        LogoutDialog.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Escape && DataContext is MainWindowViewModel vm)
            {
                vm.Account.ShowLogoutDialog = false;
                e.Handled = true;
            }
        };
        DataContextChanged += (_, _) =>
        {
            if (DataContext is MainWindowViewModel vm)
            {
                vm.ToastRequested += ShowToast;
                vm.ToastUpdated += UpdateToast;
                vm.CloseAnywayRequested += Close;
                vm.PropertyChanged += (_, e) =>
                {
                    // the close dialog takes the focus on Keep open, the safe answer
                    if (e.PropertyName == nameof(MainWindowViewModel.ShowCloseDialog) && vm.ShowCloseDialog)
                        Dispatcher.UIThread.Post(() => KeepOpen.Focus(Avalonia.Input.NavigationMethod.Tab));
                };
                // the pointer-miss warning takes the focus on Close, its only button
                vm.PointerMisses.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(Features.PointerMisses.PointerMissViewModel.ShowDialog) && vm.PointerMisses.ShowDialog)
                        Dispatcher.UIThread.Post(() => PointerMissClose.Focus(Avalonia.Input.NavigationMethod.Tab));
                };
                // the logout dialog takes the focus on Stay logged in, the safe answer
                vm.Account.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(Features.Account.AccountViewModel.ShowLogoutDialog) && vm.Account.ShowLogoutDialog)
                        Dispatcher.UIThread.Post(() => StayLoggedIn.Focus(Avalonia.Input.NavigationMethod.Tab));
                };
                vm.Mode.PropertyChanged += (_, e) =>
                {
                    // the restart dialog takes the focus on OK, and gives it back to the switch when it closes
                    if (e.PropertyName == nameof(ModeViewModel.ShowRestartDialog))
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (vm.Mode.ShowRestartDialog)
                                RestartOk.Focus(Avalonia.Input.NavigationMethod.Tab);
                            else
                                ModeSwitch.Focus(Avalonia.Input.NavigationMethod.Tab);
                        });
                    // the Hardcore note likewise, on Stay in Casual (the safe answer); a restart dialog that follows
                    // "Switch to Hardcore" takes the focus itself
                    if (e.PropertyName == nameof(ModeViewModel.ShowHardcoreNotice))
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (vm.Mode.ShowHardcoreNotice)
                                StayInCasual.Focus(Avalonia.Input.NavigationMethod.Tab);
                            else if (!vm.Mode.ShowRestartDialog)
                                ModeSwitch.Focus(Avalonia.Input.NavigationMethod.Tab);
                        });
                };
            }
        };
    }

    /// <summary>
    /// The user closes the window while unlocks haven't reached RetroAchievements: the window stays and asks first
    /// (the queue lives only in memory). A system shutdown isn't held up.
    /// </summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (e.CloseReason == WindowCloseReason.WindowClosing && DataContext is MainWindowViewModel vm && vm.AskBeforeClosing())
        {
            e.Cancel = true;
            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;
            Activate();
        }
        base.OnClosing(e);
    }

    /// <summary>
    /// The popups go with the window. Without this the app's shutdown closes them after the window is disposed, and each
    /// one's Closed handler would restack the rest against the disposed window.
    /// </summary>
    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        var open = _toasts.ToArray();
        _toasts.Clear();
        foreach (var toast in open)
            toast.Close();
        base.OnClosed(e);
    }

    /// <summary>Windows' "Animation effects" setting (SPI_GETCLIENTAREAANIMATION); other systems: on.</summary>
    private static bool SystemAnimations()
    {
        if (!OperatingSystem.IsWindows())
            return true;
        bool on = true;
        return !SystemParametersInfo(0x1042, 0, ref on, 0) || on;
    }

    [System.Runtime.InteropServices.LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool SystemParametersInfo(uint action, uint param,
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)] ref bool value,
        uint winIni);

    /// <summary>
    /// Builds and lays out one achievement row out of sight while the window is idle, then drops it. The session's first
    /// game otherwise pays the row template's one-time setup (about 25 ms more on its longest frame) when it arrives.
    /// </summary>
    private void WarmUp()
    {
        if (!this.TryFindResource(AchievementTemplates.Row, out var resource) || resource is not IDataTemplate template ||
            Content is not Panel root)
            return;
        var sample = new AchievementViewModel(new RcAchievement(0, "Warm-up", "Warm-up", 10, RcAchievement.StateActive, 3, 0, 0,
            50, "1/2", null, null, 0, RcAchievement.TypeMissable, 50, 25), new NoBadges(), null);
        sample.SetCounts(new UnlockCount(1, 1, 2));
        var row = template.Build(sample);
        if (row == null)
            return;
        row.DataContext = sample;
        // a 0 x 0 clipped host: the row is styled, templated and measured, and draws nothing
        var host = new Panel { Width = 0, Height = 0, ClipToBounds = true, IsHitTestVisible = false, Children = { row } };
        root.Children.Add(host);
        Dispatcher.UIThread.Post(() => root.Children.Remove(host), DispatcherPriority.Background);
    }

    /// <summary>The warm-up row has no badge to fetch.</summary>
    private sealed class NoBadges : IBadgeCache
    {
        public Task<Bitmap?> GetAsync(string? url) => Task.FromResult<Bitmap?>(null);
    }

    /// <summary>False keeps toasts off the screen (a still export renders them on its own).</summary>
    public bool ShowToasts { get; set; } = true;

    /// <summary>The popups open now, oldest first.</summary>
    public IReadOnlyList<ToastWindow> OpenToasts => _toasts;

    /// <summary>A popup in the bottom right corner of the screen, stacked, gone after a few seconds.</summary>
    public void ShowToast(ToastModel model)
    {
        // an engine event posted just before the window closed can still arrive after it
        if (!ShowToasts || _closed)
            return;
        var toast = new ToastWindow(model);
        _toasts.Add(toast);
        Restack();
        // the ones above a popup that went move down into its place, so the next one never lands on an open one
        toast.Closed += (_, _) =>
        {
            if (_toasts.Remove(toast))
                Restack();
        };
        toast.Show();
    }

    /// <summary>The open popups from the bottom of the screen up, oldest lowest, each as tall as it is (a popup with an
    /// action is taller), 12 px apart.</summary>
    private void Restack()
    {
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen == null)
            return;
        var area = screen.WorkingArea;
        double scale = screen.Scaling;
        int w = (int)(ToastWindow.ToastWidth * scale), gap = (int)(12 * scale);
        int y = area.Bottom;
        foreach (var t in _toasts)
        {
            y -= (int)(ToastWindow.HeightFor(t.Model) * scale) + gap;
            t.Position = new Avalonia.PixelPoint(area.Right - w - gap, y);
        }
    }

    /// <summary>News for an unlock's popup: the open one changes in place; a sticky one (a refused unlock) opens again
    /// if the first already went, so the refusal is never missed.</summary>
    public void UpdateToast(ToastModel model)
    {
        if (!ShowToasts)
            return;
        var open = _toasts.FirstOrDefault(t => model.UnlockId != 0 && t.Model.UnlockId == model.UnlockId);
        if (open != null)
        {
            open.Apply(model);
            Restack();
        }
        else if (model.Sticky)
            ShowToast(model);
    }
}
