using Avalonia.Controls;
using Avalonia.VisualTree;

namespace DSPicoRA.Companion.Features.Leaderboards;

public partial class LeaderboardsView : UserControl
{
    public LeaderboardsView() => InitializeComponent();

    /// <summary>A click anywhere on a leaderboard row opens its entries, as the site's row links do.</summary>
    private void OnLeaderboardTapped(object? sender, Avalonia.Input.TappedEventArgs e)
    {
        // the title is a link button of its own: its click already opened the page
        if (e.Source is Avalonia.Visual v && v.FindAncestorOfType<Button>(includeSelf: true) != null)
            return;
        if (sender is Control { DataContext: LeaderboardViewModel lb } && DataContext is LeaderboardsViewModel vm)
            vm.ShowLeaderboardCommand.Execute(lb);
    }
}
