using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media.Transformation;
using Avalonia.Threading;

namespace DSPicoRA.Companion.Features.NowPlaying;

public partial class NowPlayingView : UserControl
{
    private static readonly TimeSpan EntranceDuration = TimeSpan.FromMilliseconds(360);

    public NowPlayingView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is NowPlayingViewModel vm)
            {
                vm.LastUnlockArrived += FlashLastUnlock;
                vm.Game.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(GameViewModel.HasGame) && vm.Game.HasGame)
                        PlayEntrance();
                };
            }
        };
    }

    /// <summary>
    /// The game arriving: the Now playing page settles in, 8 px up out of a fade, instead of the setup strip snapping to
    /// the game and its rows. The page goes clear in the same change that brings the game, and the fade starts only
    /// after the frame that lays the game out: that frame can take a tenth of a second, and a fade started before it
    /// would show as a blank frame and a jump. A still window (the system's animations off, a still export) skips it.
    /// </summary>
    private void PlayEntrance() => SettleIn(NowPlayingPage);

    private void SettleIn(Control control)
    {
        if (TopLevel.GetTopLevel(this) is not { } window || window.Classes.Contains("still"))
            return;
        control.Transitions = null;
        // not 0: a clear visual isn't drawn at all, and the first frame that draws the new content (its glyphs, its
        // badges' textures) costs about 45 ms. At 0.01 that frame comes with the layout one, not inside the fade
        control.Opacity = 0.01;
        control.RenderTransform = TransformOperations.Parse("translateY(8px)");
        Dispatcher.UIThread.Post(() =>
        {
            var easing = new QuarticEaseOut();
            control.Transitions =
            [
                new DoubleTransition { Property = OpacityProperty, Duration = EntranceDuration, Easing = easing },
                new TransformOperationsTransition { Property = RenderTransformProperty, Duration = EntranceDuration, Easing = easing },
            ];
            control.Opacity = 1;
            control.RenderTransform = TransformOperations.Parse("translateY(0px)");
        }, DispatcherPriority.Background);
    }

    /// <summary>The "Last unlock" box lights up in RA gold and settles back.</summary>
    private void FlashLastUnlock()
    {
        LastUnlockBox.Classes.Remove("fresh");
        Dispatcher.UIThread.Post(() => LastUnlockBox.Classes.Add("fresh"), DispatcherPriority.Background);
    }
}
