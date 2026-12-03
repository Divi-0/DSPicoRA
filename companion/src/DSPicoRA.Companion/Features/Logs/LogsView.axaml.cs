using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace DSPicoRA.Companion.Features.Logs;

public partial class LogsView : UserControl
{
    private bool _logDirty, _logRefreshQueued;

    public LogsView()
    {
        InitializeComponent();
        // a selection being made or copied holds the log still; the lines that came meanwhile follow once it clears
        LogBox.PropertyChanged += (_, e) =>
        {
            if ((e.Property == TextBox.SelectionStartProperty || e.Property == TextBox.SelectionEndProperty) && _logDirty)
                QueueLogRefresh();
        };
        DataContextChanged += (_, _) =>
        {
            if (DataContext is LogsViewModel vm)
            {
                vm.LogLines.CollectionChanged += (_, _) => QueueLogRefresh();
                QueueLogRefresh();
            }
        };
    }

    /// <summary>
    /// The Logs page is one read-only text, so a drag selects across lines. New lines arrive in bursts: they are joined
    /// once per burst, and not while text is selected (setting the text would drop the selection).
    /// </summary>
    private void QueueLogRefresh()
    {
        _logDirty = true;
        if (_logRefreshQueued)
            return;
        _logRefreshQueued = true;
        Dispatcher.UIThread.Post(RefreshLog, DispatcherPriority.Background);
    }

    private void RefreshLog()
    {
        _logRefreshQueued = false;
        if (!_logDirty || DataContext is not LogsViewModel vm || LogBox.SelectionStart != LogBox.SelectionEnd)
            return;
        _logDirty = false;
        var scroller = LogBox.FindDescendantOfType<ScrollViewer>();
        // at the bottom (or not laid out yet): stay with the newest line; scrolled up: stay where the reader is
        bool follow = scroller == null || scroller.Offset.Y >= scroller.Extent.Height - scroller.Viewport.Height - 4;
        var offset = scroller?.Offset ?? default;
        LogBox.Text = string.Join(Environment.NewLine, vm.LogLines);
        if (follow)
            LogBox.CaretIndex = LogBox.Text.Length;
        else if (scroller != null)
            Dispatcher.UIThread.Post(() => scroller.Offset = offset, DispatcherPriority.Background);
    }
}
