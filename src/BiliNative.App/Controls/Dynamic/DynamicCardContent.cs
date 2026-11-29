using BiliNative.Network.Media;
using BiliNative.Network.Models;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.UI;

namespace BiliNative.App.Controls.Dynamic;

/// <summary>
/// Builds the body of a dynamic card: topic, title, text, the main card, the attached card and, for a forward, the
/// forwarded original in a grey box. Brushes are resolved for the theme of the card, which rebuilds the body when its
/// theme changes.
/// </summary>
internal sealed class DynamicCardContent
{
    private const double TextSize = 15;
    private const double TextLineHeight = 25;
    private const int FoldedLines = 6;
    private const double EmojiSize = 20;
    private const double LargeEmojiSize = 50;

    // Covers are 555 wide at most; these keep them sharp up to ~200% scaling.
    private const int CoverWidth = 1110;
    private const int CoverHeight = 624;
    private const int LinkCoverWidth = 240;
    private const int LinkCoverHeight = 150;

    private static readonly Color OverlayStrong = Color.FromArgb(0xCC, 0, 0, 0);
    private static readonly Color OverlayTitle = Color.FromArgb(0x99, 0, 0, 0);
    private static readonly Color DurationFill = Color.FromArgb(0xCC, 0x18, 0x19, 0x1C);
    private static readonly Color HintFill = Color.FromArgb(0xF2, 0x18, 0x19, 0x1C);

    private readonly FrameworkElement _owner;
    private readonly double _scale;

    /// <param name="owner">The card: the theme source of the brushes and the anchor of the picture preview.</param>
    public DynamicCardContent(FrameworkElement owner)
    {
        _owner = owner;
        _scale = Math.Max(1, owner.XamlRoot?.RasterizationScale ?? 1);
    }

    private Brush B(string key) => ThemeBrushes.Get(_owner, key);

    /// <summary>Adds the body of <paramref name="entry"/>'s dynamic to <paramref name="target"/>.</summary>
    public void Build(Panel target, DynamicEntry entry)
    {
        var item = entry.Item;
        AddParts(target, item, entry, original: false);
        if (item.Original is { } original)
        {
            var box = new StackPanel { Spacing = 10 };
            if (original.Kind != DynamicKind.Unavailable && original.Author.Name.Length > 0)
            {
                box.Children.Add(new TextBlock
                {
                    Text = "@" + original.Author.Name,
                    FontSize = 14,
                    LineHeight = 20,
                    LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                    Foreground = B("TextLinkBrush"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
            }
            AddParts(box, original, entry, original: true);
            target.Children.Add(new Border
            {
                Background = B("GraphBgThinBrush"),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12),
                Child = box,
            });
        }
    }

    private void AddParts(Panel target, DynamicItem item, DynamicEntry entry, bool original)
    {
        var before = target.Children.Count;
        if (item.Topic is { } topic)
        {
            target.Children.Add(Topic(topic));
        }
        if (item.Title is { } title)
        {
            target.Children.Add(Title(title, item.Kind == DynamicKind.Article ? item.Url : null));
        }
        if (item.Text is { } text)
        {
            target.Children.Add(Text(text, item.Url, entry, original));
        }
        if (item.Content is { } content && CreateContent(content, item) is { } view)
        {
            target.Children.Add(view);
        }
        if (item.Attachment is { } attachment)
        {
            target.Children.Add(Attachment(attachment));
        }
        // A forward without a comment shows just the original below.
        if (target.Children.Count == before && item.Original is null)
        {
            target.Children.Add(Unsupported(item.Url));
        }
    }

    #region Text

    private FrameworkElement Topic(DynamicTopic topic)
    {
        var block = new TextBlock
        {
            FontSize = 14,
            LineHeight = 20,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            Foreground = B("TextLinkBrush"),
            Text = "#" + topic.Name.Trim('#'),
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        return topic.Url is { } url ? Clickable(block, () => DynamicActions.OpenWeb(url)) : block;
    }

    private FrameworkElement Title(string title, string? url)
    {
        var block = new TextBlock
        {
            Text = title,
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            LineHeight = 25,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextWrapping = TextWrapping.Wrap,
            Foreground = B("Text1Brush"),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        return url is null ? block : Clickable(block, () => DynamicActions.OpenWeb(url));
    }

    /// <summary>
    /// The text, folded to <see cref="FoldedLines"/> lines with 展开 / 收起 when longer. Text the server shortened
    /// ends with 全文, which opens the dynamic's web page.
    /// </summary>
    private FrameworkElement Text(DynamicRichText text, string? url, DynamicEntry entry, bool original)
    {
        var block = new RichTextBlock
        {
            FontSize = TextSize,
            LineHeight = TextLineHeight,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsTextSelectionEnabled = false,
            Foreground = B("Text1Brush"),
            FontFamily = (FontFamily)Application.Current.Resources["BiliFontFamily"],
            OpticalMarginAlignment = OpticalMarginAlignment.None,
            TextLineBounds = TextLineBounds.Full,
            IsTextScaleFactorEnabled = false,
        };
        var paragraph = new Paragraph();
        foreach (var node in text.Nodes)
        {
            AppendNode(paragraph.Inlines, node);
        }
        block.Blocks.Add(paragraph);

        if (text.IsTruncated && url is not null)
        {
            var panel = new StackPanel { Spacing = 2 };
            panel.Children.Add(block);
            panel.Children.Add(FoldButton("全文", () => DynamicActions.OpenWeb(url)));
            return panel;
        }

        bool Expanded() => original ? entry.IsOriginalExpanded : entry.IsExpanded;
        block.MaxLines = Expanded() ? 0 : FoldedLines;

        var toggleText = new TextBlock();
        FrameworkElement? toggle = null;
        toggle = FoldButton(toggleText, () =>
        {
            var expanded = !Expanded();
            if (original)
            {
                entry.IsOriginalExpanded = expanded;
            }
            else
            {
                entry.IsExpanded = expanded;
            }
            block.MaxLines = expanded ? 0 : FoldedLines;
            Update();
        });

        void Update()
        {
            toggleText.Text = Expanded() ? "收起" : "展开";
            toggle!.Visibility = Expanded() || block.IsTextTrimmed ? Visibility.Visible : Visibility.Collapsed;
        }

        block.IsTextTrimmedChanged += (_, _) => Update();
        block.SizeChanged += (_, _) => Update();
        Update();

        var host = new StackPanel { Spacing = 2 };
        host.Children.Add(block);
        host.Children.Add(toggle);
        return host;
    }

    private FrameworkElement FoldButton(string text, Action invoke) => FoldButton(new TextBlock { Text = text }, invoke);

    private FrameworkElement FoldButton(TextBlock label, Action invoke)
    {
        label.FontSize = 14;
        label.LineHeight = 22;
        label.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        label.Foreground = B("TextLinkBrush");
        label.HorizontalAlignment = HorizontalAlignment.Left;
        return Clickable(label, invoke);
    }

    private void AppendNode(InlineCollection inlines, DynamicTextNode node)
    {
        switch (node.Kind)
        {
            case DynamicTextNodeKind.Text:
                AppendPlain(inlines, node.Text);
                break;
            case DynamicTextNodeKind.Emoji when node.EmojiUrl is { } emoji:
                inlines.Add(new InlineUIContainer { Child = Emoji(emoji, node.IsLargeEmoji) });
                break;
            case DynamicTextNodeKind.Emoji:
                AppendPlain(inlines, node.Text);
                break;
            case DynamicTextNodeKind.Mention when long.TryParse(node.Rid, out var mid) && mid > 0:
                inlines.Add(Link(node.Text, () => DynamicActions.OpenSpace(mid)));
                break;
            case DynamicTextNodeKind.Mention:
                inlines.Add(new Run { Text = node.Text, Foreground = B("TextLinkBrush") });
                break;
            case DynamicTextNodeKind.Video when node.Rid is { } bvid:
                inlines.Add(Link(node.Text, () => DynamicActions.OpenVideo(bvid)));
                break;
            case DynamicTextNodeKind.Pictures when node.Pictures is { Count: > 0 } pictures:
                inlines.Add(Link(node.Text, () => DynamicActions.ShowPictures(_owner, pictures, 0)));
                break;
            default:
                if (node.Url is { } url)
                {
                    inlines.Add(Link(node.Text, () => DynamicActions.OpenWeb(url)));
                }
                else
                {
                    inlines.Add(new Run { Text = node.Text, Foreground = B("TextLinkBrush") });
                }
                break;
        }
    }

    private static void AppendPlain(InlineCollection inlines, string text)
    {
        var lines = text.Replace("\r", string.Empty, StringComparison.Ordinal).Split('\n');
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

    private Hyperlink Link(string text, Action invoke)
    {
        var link = new Hyperlink { Foreground = B("TextLinkBrush"), UnderlineStyle = UnderlineStyle.None };
        link.Inlines.Add(new Run { Text = text });
        link.Click += (_, _) => invoke();
        return link;
    }

    private Image Emoji(string url, bool large)
    {
        var size = large ? LargeEmojiSize : EmojiSize;
        return new Image
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            Source = Bitmap(url, size),
            // The image bottom sits on the text baseline; the negative margin lowers it to the descender line.
            Margin = new Thickness(1, 0, 1, -4),
        };
    }

    #endregion

    #region Main card

    private FrameworkElement? CreateContent(DynamicContent content, DynamicItem item) => content switch
    {
        DynamicVideoContent video => Cover(
            video.CoverUrl,
            video.Title,
            badge: null,
            [video.DurationText],
            [("DynamicCardPlayCount", video.PlayText), ("DynamicCardDanmakuCount", video.DanmakuText)],
            showPlay: true,
            () => DynamicActions.OpenVideo(video.Bvid, video.Title, video.CoverUrl)),
        DynamicPgcContent pgc => Cover(
            pgc.CoverUrl,
            pgc.Title,
            pgc.BadgeText,
            [],
            [("DynamicCardPlayCount", pgc.PlayText), ("DynamicCardDanmakuCount", pgc.DanmakuText)],
            showPlay: true,
            pgc.Url is { } pgcUrl ? () => DynamicActions.OpenWeb(pgcUrl) : null),
        DynamicLiveContent live => Cover(
            live.CoverUrl,
            live.Title,
            live.IsLive ? "直播中" : "直播已结束",
            [],
            [(null, string.Join(" · ", new[] { live.AreaName, live.StatusText }.Where(part => part.Length > 0)))],
            showPlay: false,
            () => DynamicActions.OpenWeb(live.Url)),
        DynamicPicturesContent pictures => Pictures(pictures.Pictures),
        DynamicLinkContent link => LinkCard(string.Empty, link.Title, link.Description, link.CoverUrl, link.BadgeText, link.Url is { } linkUrl ? () => DynamicActions.OpenWeb(linkUrl) : null),
        DynamicUnavailableContent unavailable => Notice(unavailable.Tips),
        _ => null,
    };

    /// <summary>
    /// 16:9 cover with the title over its top, counts along its bottom and, on hover, the 「点击进入详情页」 hint; the whole
    /// cover opens the target.
    /// </summary>
    private FrameworkElement Cover(
        string coverUrl,
        string title,
        string? badge,
        IReadOnlyList<string> capsules,
        IReadOnlyList<(string? Icon, string Text)> stats,
        bool showPlay,
        Action? invoke)
    {
        var grid = new AspectCoverGrid { CornerRadius = new CornerRadius(6), Background = B("CoverPlaceholderBrush") };
        if (Uri.TryCreate(BiliImageUrl.Resize(coverUrl, CoverWidth, CoverHeight, BiliImageFormat.Jpeg), UriKind.Absolute, out var uri))
        {
            grid.Children.Add(new Border
            {
                Background = new ImageBrush
                {
                    Stretch = Stretch.UniformToFill,
                    ImageSource = new BitmapImage(uri) { DecodePixelType = DecodePixelType.Logical, DecodePixelWidth = 555 },
                },
            });
        }

        var top = new Grid
        {
            VerticalAlignment = VerticalAlignment.Top,
            Padding = new Thickness(10, 8, 10, 24),
            Background = Gradient(OverlayTitle, Colors.Transparent),
        };
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            LineHeight = 21,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            Foreground = new SolidColorBrush(Colors.White),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 2,
            TextWrapping = TextWrapping.Wrap,
        });
        if (badge is { Length: > 0 })
        {
            var badgeView = new Border
            {
                Margin = new Thickness(10, 0, 0, 0),
                Padding = new Thickness(6, 2, 6, 2),
                CornerRadius = new CornerRadius(4),
                VerticalAlignment = VerticalAlignment.Top,
                Background = B("BrandPinkBrush"),
                Child = new TextBlock { Text = badge, FontSize = 12, Foreground = new SolidColorBrush(Colors.White) },
            };
            Grid.SetColumn(badgeView, 1);
            top.Children.Add(badgeView);
        }
        grid.Children.Add(top);

        var bottom = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Bottom,
            Padding = new Thickness(10, 24, 10, 10),
            Spacing = 12,
            Background = Gradient(Colors.Transparent, OverlayStrong),
        };
        foreach (var capsule in capsules.Where(text => text.Length > 0))
        {
            bottom.Children.Add(new Border
            {
                Padding = new Thickness(6, 1, 6, 1),
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(DurationFill),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = capsule, FontSize = 14, LineHeight = 20, Foreground = new SolidColorBrush(Colors.White) },
            });
        }
        foreach (var (icon, text) in stats.Where(stat => stat.Text.Length > 0))
        {
            var stat = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            if (icon is not null)
            {
                stat.Children.Add(new BiliIcon { Glyph = icon, Width = 18, Height = 18, Foreground = new SolidColorBrush(Colors.White) });
            }
            stat.Children.Add(new TextBlock { Text = text, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(Colors.White) });
            bottom.Children.Add(stat);
        }
        grid.Children.Add(bottom);

        if (showPlay)
        {
            grid.Children.Add(new BiliIcon
            {
                Glyph = "PlayerCenterPlay",
                Width = 48,
                Height = 48,
                Margin = new Thickness(0, 0, 10, 10),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Foreground = new SolidColorBrush(Colors.White),
            });
        }

        if (invoke is null)
        {
            return grid;
        }

        var hint = new Border
        {
            Padding = new Thickness(24, 10, 24, 10),
            CornerRadius = new CornerRadius(37),
            Background = new SolidColorBrush(HintFill),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
            Child = new TextBlock { Text = "点击进入详情页", FontSize = 14, Foreground = new SolidColorBrush(Colors.White) },
        };
        grid.Children.Add(hint);
        grid.PointerEntered += (_, _) => hint.Visibility = Visibility.Visible;
        grid.PointerExited += (_, _) => hint.Visibility = Visibility.Collapsed;
        grid.PointerCanceled += (_, _) => hint.Visibility = Visibility.Collapsed;
        return Clickable(grid, invoke);
    }

    private FrameworkElement Pictures(IReadOnlyList<DynamicPicture> pictures)
    {
        var shown = pictures.Take(9).ToList();
        var aspect = 1d;
        if (shown.Count == 1 && shown[0] is { Width: > 0, Height: > 0 } first)
        {
            // Very long or very wide pictures are cropped to the box.
            aspect = Math.Clamp((double)first.Height / first.Width, 9d / 16, 4d / 3);
        }
        var grid = new DynamicPictureGrid { SingleAspect = aspect, HorizontalAlignment = HorizontalAlignment.Left };

        // Thumbnails are requested for the largest tile or box a 555 wide card shows.
        var tile = DynamicPictureGrid.TileSize(555) * _scale;
        var single = DynamicPictureGrid.SingleSize(555, aspect);
        for (var i = 0; i < shown.Count; i++)
        {
            var index = i;
            var url = shown.Count == 1
                ? DynamicActions.Thumbnail(shown[i].Url, single.Width * _scale, single.Height * _scale)
                : DynamicActions.Thumbnail(shown[i].Url, tile, tile);
            var cell = new Border
            {
                CornerRadius = new CornerRadius(shown.Count == 1 ? 6 : 4),
                Background = B("GraphBgRegularBrush"),
            };
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                cell.Child = new Border
                {
                    Background = new ImageBrush
                    {
                        Stretch = Stretch.UniformToFill,
                        ImageSource = new BitmapImage(uri) { DecodePixelType = DecodePixelType.Logical, DecodePixelWidth = shown.Count == 1 ? (int)single.Width : (int)(tile / _scale) },
                    },
                };
            }
            grid.Children.Add(Clickable(cell, () => DynamicActions.ShowPictures(_owner, pictures, index), zoomCursor: true));
        }
        return grid;
    }

    /// <summary>Grey card: optional caption, cover on the left, title and description on the right.</summary>
    private FrameworkElement LinkCard(string caption, string title, string description, string coverUrl, string? badge, Action? invoke)
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        if (Uri.TryCreate(BiliImageUrl.Resize(coverUrl, LinkCoverWidth, LinkCoverHeight, BiliImageFormat.Jpeg), UriKind.Absolute, out var uri))
        {
            row.Children.Add(new Border
            {
                Width = 120,
                Height = 75,
                CornerRadius = new CornerRadius(4),
                Background = new ImageBrush
                {
                    Stretch = Stretch.UniformToFill,
                    ImageSource = new BitmapImage(uri) { DecodePixelType = DecodePixelType.Logical, DecodePixelWidth = 120 },
                },
            });
        }
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 4 };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (badge is { Length: > 0 })
        {
            titleRow.Children.Add(new Border
            {
                Padding = new Thickness(4, 0, 4, 0),
                CornerRadius = new CornerRadius(2),
                BorderThickness = new Thickness(1),
                BorderBrush = B("BrandPinkBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = badge, FontSize = 12, LineHeight = 16, Foreground = B("BrandPinkBrush") },
            });
        }
        var titleText = new TextBlock
        {
            Text = title,
            FontSize = 14,
            LineHeight = 20,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            MaxLines = 2,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = B("Text1Brush"),
        };
        TitleExpander.SetIsEnabled(titleText, true);
        info.Children.Add(titleText);
        if (titleRow.Children.Count > 0)
        {
            info.Children.Insert(0, titleRow);
        }
        if (description.Length > 0)
        {
            info.Children.Add(new TextBlock
            {
                Text = description,
                FontSize = 12,
                LineHeight = 17,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                MaxLines = 2,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = B("Text3Brush"),
            });
        }
        Grid.SetColumn(info, row.Children.Count);
        row.Children.Add(info);

        var card = new Border
        {
            Background = B("GraphBgThinBrush"),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12),
            Child = row,
        };
        if (caption.Length > 0)
        {
            var captioned = new StackPanel { Spacing = 6 };
            captioned.Children.Add(new TextBlock { Text = caption, FontSize = 12, Foreground = B("Text3Brush") });
            captioned.Children.Add(card);
            return invoke is null ? captioned : Clickable(captioned, invoke);
        }
        return invoke is null ? card : Clickable(card, invoke);
    }

    private FrameworkElement Attachment(DynamicAttachment attachment)
    {
        Action? invoke = attachment switch
        {
            { Kind: DynamicAttachmentKind.Video, Bvid: { } bvid } => () => DynamicActions.OpenVideo(bvid, attachment.Title),
            { Url: { } url } => () => DynamicActions.OpenWeb(url),
            _ => null,
        };
        var caption = attachment.HeadText.Length > 0
            ? attachment.HeadText
            : attachment.Kind switch
            {
                DynamicAttachmentKind.Reserve => "预约",
                DynamicAttachmentKind.Vote => "投票",
                _ => string.Empty,
            };
        return LinkCard(caption, attachment.Title, attachment.Description, attachment.CoverUrl, null, invoke);
    }

    private FrameworkElement Notice(string text) => new Border
    {
        Background = B("GraphBgRegularBrush"),
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(12),
        Child = new TextBlock { Text = text, FontSize = 14, Foreground = B("Text3Brush"), TextWrapping = TextWrapping.Wrap },
    };

    /// <summary>A dynamic of a kind the app cannot show: a note and, when it has one, the link to its web page.</summary>
    private FrameworkElement Unsupported(string? url)
    {
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(new TextBlock { Text = "暂不支持显示此类动态", FontSize = 14, Foreground = B("Text3Brush") });
        if (url is not null)
        {
            panel.Children.Add(FoldButton("在网页中查看", () => DynamicActions.OpenWeb(url)));
        }
        return new Border
        {
            Background = B("GraphBgThinBrush"),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12),
            Child = panel,
        };
    }

    #endregion

    private static LinearGradientBrush Gradient(Color from, Color to)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        brush.GradientStops.Add(new GradientStop { Color = from, Offset = 0 });
        brush.GradientStops.Add(new GradientStop { Color = to, Offset = 1 });
        return brush;
    }

    private static BitmapImage? Bitmap(string url, double size) => Uri.TryCreate(url, UriKind.Absolute, out var uri)
        ? new BitmapImage(uri) { DecodePixelType = DecodePixelType.Logical, DecodePixelWidth = (int)size }
        : null;

    /// <summary>Makes <paramref name="element"/> a click target with the hand (or zoom) pointer.</summary>
    private static FrameworkElement Clickable(FrameworkElement element, Action invoke, bool zoomCursor = false)
    {
        if (element is Panel { Background: null } panel)
        {
            panel.Background = new SolidColorBrush(Colors.Transparent);
        }
        if (zoomCursor)
        {
            ZoomCursor.Apply(element);
        }
        else
        {
            HandCursor.Apply(element);
        }
        element.Tapped += (_, e) =>
        {
            e.Handled = true;
            invoke();
        };
        return element;
    }
}
