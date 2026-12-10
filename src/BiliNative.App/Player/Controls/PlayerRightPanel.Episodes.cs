using BiliNative.App.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace BiliNative.App.Player.Controls;

/// <summary>
/// 选集 under the toolbar: the episodes of the collection or the parts of the video, folded down to the one being
/// played on request and shown last to first from the icon of the header; and the 相关推荐 heading that sets the
/// related videos apart from them.
/// </summary>
public sealed partial class PlayerRightPanel
{
    /// <summary>The list is open; folding it away holds for the videos that follow in the window.</summary>
    private bool _episodesOpen = true;

    private static readonly Brush Transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);

    private void InitializeEpisodes() => EpisodeCards.EpisodeInvoked += entry => ViewModel?.OpenEpisode(entry);

    private void SyncEpisodes()
    {
        var vm = ViewModel!;
        var list = vm.Episodes;
        EpisodeSection.Visibility = list is null ? Visibility.Collapsed : Visibility.Visible;
        if (list is null)
        {
            EpisodeCards.Show(null, -1);
            return;
        }
        EpisodeTitleText.Text = list.Title;
        EpisodeCountText.Text = vm.EpisodeIndex >= 0
            ? $"（{vm.EpisodeIndex + 1}/{list.Entries.Count}）"
            : $"（共 {list.Entries.Count} 个）";
        EpisodeCards.Show(list, vm.EpisodeIndex, vm.EpisodesReversed);
        SyncEpisodeOrderButton();
        SyncEpisodesOpen();
        EpisodeCards.ScrollToCurrent();
    }

    /// <summary>The order of the list changed: it shows its first entry, the last of the collection when reversed.</summary>
    private void SyncEpisodeOrder()
    {
        var vm = ViewModel!;
        if (vm.Episodes is null)
        {
            return;
        }
        EpisodeCards.Show(vm.Episodes, vm.EpisodeIndex, vm.EpisodesReversed);
        SyncEpisodeOrderButton();
        if (EpisodeCards.IsFolded)
        {
            EpisodeCards.ScrollToCurrent();
        }
        else
        {
            EpisodeCards.ScrollToStart();
        }
    }

    private void SyncEpisodeOrderButton()
    {
        var reversed = ViewModel!.EpisodesReversed;
        var action = reversed ? "正序" : "倒序";
        BiliToolTip.SetText(EpisodeOrderButton, action);
        AutomationProperties.SetName(EpisodeOrderButton, action);
        EpisodeOrderFlip.ScaleY = reversed ? -1 : 1;
    }

    private void SyncEpisodesOpen()
    {
        // Folded, the box keeps the entry being played in view.
        if (EpisodeCards.IsFolded == _episodesOpen)
        {
            EpisodeCards.IsFolded = !_episodesOpen;
        }
        EpisodeToggleText.Text = _episodesOpen ? "收起" : "展开";
        EpisodeToggleRotation.Angle = _episodesOpen ? 180 : 0;
    }

    private void OnEpisodeHeaderTapped(object sender, TappedRoutedEventArgs e)
    {
        _episodesOpen = !_episodesOpen;
        SyncEpisodesOpen();
    }

    private void OnEpisodeOrderTapped(object sender, TappedRoutedEventArgs e)
    {
        // The icon is not the header: the list does not fold. Folded, it opens, as the point is to see the other end.
        e.Handled = true;
        if (ViewModel is not { Episodes: not null } vm)
        {
            return;
        }
        if (!_episodesOpen)
        {
            _episodesOpen = true;
            SyncEpisodesOpen();
        }
        vm.EpisodesReversed = !vm.EpisodesReversed;
    }

    private void OnEpisodeOrderPointerEntered(object sender, PointerRoutedEventArgs e) =>
        EpisodeOrderButton.Background = ThemeBrushes.Get(this, "GraphBgThickBrush");

    private void OnEpisodeOrderPointerExited(object sender, PointerRoutedEventArgs e) =>
        EpisodeOrderButton.Background = Transparent;

    private void SyncRelatedHeader() =>
        RelatedHeader.Visibility = ViewModel?.Related.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    private void OnEpisodeHeaderPointerEntered(object sender, PointerRoutedEventArgs e) =>
        EpisodeToggleText.Foreground = ThemeBrushes.Get(this, "BrandPinkBrush");

    private void OnEpisodeHeaderPointerExited(object sender, PointerRoutedEventArgs e) =>
        EpisodeToggleText.Foreground = ThemeBrushes.Get(this, "Text2Brush");
}
