using BiliNative.App.Controls;
using BiliNative.Network.Text;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;

namespace BiliNative.App.Player.Controls;

/// <summary>
/// The video description: its web addresses are brand_blue links that open in the browser (after a confirmation,
/// see <see cref="LinkLauncher"/>), right-clicking one offers 「复制链接地址」, and 「复制」 copies the whole text.
/// </summary>
public sealed partial class PlayerRightPanel
{
    private const double LinkMenuWidth = 128;

    /// <summary>Distance by which a point may miss a character of a link and still be on it.</summary>
    private const double LinkHitSlop = 1;

    /// <summary>The text of each link of the shown description and the address it opens.</summary>
    private readonly List<(Run Text, Uri Url)> _descriptionLinks = [];

    /// <summary>Fills the description and its footer; rebuilt on a theme change for the link colours.</summary>
    private void SyncDescription()
    {
        var detail = ViewModel!.Detail;
        var description = (detail?.Description ?? string.Empty).Replace("\r", string.Empty, StringComparison.Ordinal);
        var hasDescription = description.Length > 0;
        var hasCopyright = detail?.Copyright == 1;
        DescriptionText.Blocks.Clear();
        _descriptionLinks.Clear();
        DescriptionText.Visibility = hasDescription ? Visibility.Visible : Visibility.Collapsed;
        CopyDescriptionButton.Visibility = hasDescription ? Visibility.Visible : Visibility.Collapsed;
        CopyrightNotice.Visibility = hasCopyright ? Visibility.Visible : Visibility.Collapsed;
        DescriptionFooter.Visibility = hasDescription || hasCopyright ? Visibility.Visible : Visibility.Collapsed;
        if (!hasDescription)
        {
            return;
        }

        // A hyperlink takes its hover and pressed colours from these resources rather than from its Foreground.
        DescriptionText.Resources["HyperlinkForegroundPointerOver"] = ThemeBrushes.Get(this, "BrandBlueHoverBrush");
        DescriptionText.Resources["HyperlinkForegroundPressed"] = ThemeBrushes.Get(this, "BrandBlueActiveBrush");
        var blue = ThemeBrushes.Get(this, "BrandBlueBrush");
        var paragraph = new Paragraph();
        foreach (var segment in TextLinks.Split(description))
        {
            if (segment.Url is not { } url)
            {
                AppendLines(paragraph.Inlines, segment.Text);
                continue;
            }
            var link = new Hyperlink
            {
                Foreground = blue,
                UnderlineStyle = UnderlineStyle.None,
                IsTabStop = false,
                AllowFocusOnInteraction = false,
            };
            var run = new Run { Text = segment.Text };
            link.Inlines.Add(run);
            link.Click += (_, _) => _ = OpenLinkAsync(url);
            paragraph.Inlines.Add(link);
            _descriptionLinks.Add((run, url));
        }
        DescriptionText.Blocks.Add(paragraph);
    }

    private static void AppendLines(InlineCollection inlines, string text)
    {
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > 0)
            {
                inlines.Add(new LineBreak());
            }
            if (lines[i].Length > 0)
            {
                inlines.Add(new Run { Text = lines[i] });
            }
        }
    }

    private void OnCopyDescriptionClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel!.Detail?.Description is { Length: > 0 } description)
        {
            CopyText(description);
        }
    }

    private async Task OpenLinkAsync(Uri url)
    {
        var result = await LinkLauncher.OpenAsync(this, url);
        FocusReturnRequested?.Invoke(this, EventArgs.Empty);
        if (result == LinkOpenResult.Failed)
        {
            ViewModel!.ShowToast("无法打开浏览器，请稍后重试");
        }
    }

    /// <summary>A right-click on a link opens 「复制链接地址」; elsewhere the text keeps its own copy menu.</summary>
    private void OnDescriptionContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (!args.TryGetPosition(DescriptionText, out var point) || LinkAt(point) is not { } url)
        {
            return;
        }
        args.Handled = true;
        BiliMenu.ShowAt(DescriptionText, point, [new BiliMenuItem("复制链接地址", () => CopyText(url.OriginalString))], LinkMenuWidth);
    }

    /// <summary>The address of the link under <paramref name="point"/> (in description coordinates), if any.</summary>
    private Uri? LinkAt(Point point)
    {
        if (_descriptionLinks.Count == 0 || DescriptionText.GetPositionFromPoint(point) is not { } position)
        {
            return null;
        }
        foreach (var (text, url) in _descriptionLinks)
        {
            var start = text.ContentStart.Offset;
            var end = text.ContentEnd.Offset;
            if (position.Offset < start || position.Offset > end)
            {
                continue;
            }
            // The nearest position is returned for any point, also one beside the text or on the next character:
            // the point has to lie on a character of the link next to that position.
            if ((position.Offset < end && IsOn(position.GetCharacterRect(LogicalDirection.Forward), point))
                || (position.Offset > start && IsOn(position.GetCharacterRect(LogicalDirection.Backward), point)))
            {
                return url;
            }
        }
        return null;

        static bool IsOn(Rect rect, Point point) =>
            point.X >= rect.Left - LinkHitSlop && point.X <= rect.Right + LinkHitSlop
            && point.Y >= rect.Top - LinkHitSlop && point.Y <= rect.Bottom + LinkHitSlop;
    }
}
