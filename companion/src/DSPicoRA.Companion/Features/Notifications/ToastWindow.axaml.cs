using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace DSPicoRA.Companion.Features.Notifications;

public partial class ToastWindow : Window
{
    public const double ToastWidth = 380, ToastHeight = 100, ActionToastHeight = 128;

    /// <summary>A popup with an action has a row more.</summary>
    public static double HeightFor(ToastModel model) => model.ActionText != null ? ActionToastHeight : ToastHeight;
    private static readonly TimeSpan ShownFor = TimeSpan.FromSeconds(6);

    private static readonly IBrush Gold = new SolidColorBrush(Color.Parse("#CC9900"));
    private static readonly IBrush Blue = new SolidColorBrush(Color.Parse("#2C97FA"));
    private static readonly IBrush Muted = new SolidColorBrush(Color.Parse("#8C8C8C"));
    private static readonly IBrush Danger = new SolidColorBrush(Color.Parse("#F87171"));

    private readonly DispatcherTimer _closeTimer;

    /// <summary>What it shows now; an unlock's popup changes when RetroAchievements answers (<see cref="Apply"/>).</summary>
    public ToastModel Model { get; private set; }

    public ToastWindow() : this(new ToastModel(ToastKind.Unlock, "", "", null, null)) { }

    public ToastWindow(ToastModel model)
    {
        InitializeComponent();
        Model = model;
        _closeTimer = new DispatcherTimer { Interval = ShownFor };
        _closeTimer.Tick += (_, _) => Close();
        Apply(model);
        PointerPressed += (_, _) => Close();
        // the pointer on the popup holds it: it goes a few seconds after the pointer leaves
        PointerEntered += (_, _) => _closeTimer.Stop();
        PointerExited += (_, _) =>
        {
            if (!Model.Sticky)
                _closeTimer.Start();
        };
        ActionButton.Click += (_, e) =>
        {
            e.Handled = true;
            Model.Action?.Invoke();
            Close();
        };
    }

    /// <summary>Shows the model. A sticky popup stays until clicked; otherwise it goes a few seconds after its last change,
    /// so an unlock that turns from "Earned" to "Unlocked" stays long enough to be read, and not while the pointer is on it.</summary>
    public void Apply(ToastModel model)
    {
        Model = model;
        // unlocks in RA gold, a refused unlock in red, leaderboards and game start in RA blue, a failed attempt and a
        // server notice muted
        var accent = model.Kind switch
        {
            ToastKind.Unlock => Gold,
            ToastKind.UnlockRejected => Danger,
            ToastKind.LeaderboardFailed or ToastKind.Notice => Muted,
            _ => Blue,
        };
        EventText.Foreground = accent;
        BadgeFrame.BorderBrush = accent;
        EventText.Text = model.Event;
        TitleText.Text = model.Title;
        BodyText.Text = model.Body ?? "";
        BodyText.IsVisible = !string.IsNullOrEmpty(model.Body);
        if (model.Badge != null || BadgeImage.Source == null)
            BadgeImage.Source = model.Badge;
        BadgeFrame.IsVisible = BadgeImage.Source != null;
        ActionText.Text = model.ActionText ?? "";
        ActionButton.IsVisible = model.ActionText != null;
        Height = HeightFor(model);
        _closeTimer.Stop();
        if (!model.Sticky && !IsPointerOver)
            _closeTimer.Start();
    }
}
