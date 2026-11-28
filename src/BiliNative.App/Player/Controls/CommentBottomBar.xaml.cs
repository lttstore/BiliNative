using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BiliNative.App.Player.Controls;

/// <summary>
/// Overlay at the bottom of a comment list: the comment box pinned there while the list's own box is scrolled out of
/// view, and the 「顶部」 button.
/// </summary>
internal sealed partial class CommentBottomBar : UserControl
{
    /// <summary>Scroll offset after which 「顶部」 is shown.</summary>
    private const double TopButtonOffset = 200;

    public CommentBottomBar() => InitializeComponent();

    /// <summary>The pinned comment box.</summary>
    public CommentComposer Composer => PinnedComposer;

    /// <summary>The pinned comment box is shown, the list's own one being scrolled out of view.</summary>
    public bool IsPinned => PinnedHost.Visibility == Visibility.Visible;

    /// <summary>「顶部」 was clicked.</summary>
    public event Action? TopRequested;

    /// <param name="offset">Vertical scroll offset of the list.</param>
    /// <param name="composerBottom">Offset at which the list's own comment box has left the viewport.</param>
    public void Update(double offset, double composerBottom)
    {
        PinnedHost.Visibility = offset >= composerBottom ? Visibility.Visible : Visibility.Collapsed;
        TopButton.Visibility = offset > TopButtonOffset ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnTopClick(object sender, RoutedEventArgs e) => TopRequested?.Invoke();
}
