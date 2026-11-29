using BiliNative.App.Controls;
using BiliNative.App.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;
using CommentAttitude = BiliNative.Network.Models.CommentAttitude;

namespace BiliNative.App.Player.Controls;

/// <summary>
/// One comment row: avatar, name, level badge, time, body, pictures, actions and labels. A top-level comment in the
/// list also shows its reply box, which leads to the reply detail page. Pictures open in the lightbox.
/// </summary>
internal sealed partial class CommentItemView : UserControl
{
    /// <summary>The reply box shows at most this many of the replies the list response carries.</summary>
    private const int MaxPreviewReplies = 2;

    private const double SinglePictureHeight = 180;
    private const double SinglePictureMaxWidth = 240;
    private const double MinPictureAspect = 3d / 4;
    private const double MaxPictureAspect = 3;
    private const double GridPictureSize = 96;
    private const int GridPictureColumns = 3;
    private const double PictureGap = 5;

    /// <summary>Badge colour per account level 0-6.</summary>
    private static readonly Color[] s_levelColors =
    [
        Color.FromArgb(0xFF, 0xBF, 0xBF, 0xBF),
        Color.FromArgb(0xFF, 0xBF, 0xBF, 0xBF),
        Color.FromArgb(0xFF, 0x95, 0xDD, 0xB2),
        Color.FromArgb(0xFF, 0x92, 0xD1, 0xE5),
        Color.FromArgb(0xFF, 0xFF, 0xB3, 0x7C),
        Color.FromArgb(0xFF, 0xFF, 0x6C, 0x00),
        Color.FromArgb(0xFF, 0xF0, 0x4C, 0x49),
    ];

    private VideoComment? _comment;
    private CommentRowHost? _host;
    private bool _hovered;
    private bool _menuOpen;

    public CommentItemView()
    {
        InitializeComponent();
        ThemeBrushes.Track(this, () => Render());
    }

    /// <summary>Draws the line that separates the row from the next one.</summary>
    public bool ShowDivider
    {
        get => Root.BorderThickness.Bottom > 0;
        set => Root.BorderThickness = new Thickness(0, 0, 0, value ? 1 : 0);
    }

    public void Bind(VideoComment comment, CommentRowHost host)
    {
        if (_comment is { } previous)
        {
            previous.Changed -= OnCommentChanged;
        }
        _comment = comment;
        _host = host;
        comment.Changed += OnCommentChanged;
        _hovered = _menuOpen = false;
        UpdateMoreButton();
        Render();
    }

    /// <summary>Releases the comment; called when the view is recycled.</summary>
    public void Unbind()
    {
        if (_comment is { } comment)
        {
            comment.Changed -= OnCommentChanged;
        }
        _comment = null;
        _host = null;
        FaceBrush.ImageSource = null;
        BodyText.Blocks.Clear();
        PictureHost.Children.Clear();
        LabelHost.Children.Clear();
        PreviewHost.Children.Clear();
    }

    private void Render()
    {
        if (_comment is not { } comment)
        {
            return;
        }

        FaceBrush.ImageSource = PlayerImages.Cover(comment.Face, 30);
        NameText.Text = comment.UserName;
        NameText.Foreground = ParseColor(comment.NameColor) is { } nameColor ? new SolidColorBrush(nameColor) : Text2Probe.Foreground;
        LevelBadge.Background = new SolidColorBrush(s_levelColors[Math.Clamp(comment.Level, 0, s_levelColors.Length - 1)]);
        LevelText.Text = $"LV{comment.Level}";
        SeniorMark.Visibility = comment.IsSenior ? Visibility.Visible : Visibility.Collapsed;
        TimeText.Text = comment.Location is { } location
            ? $"{PlayerFormat.RelativeTime(comment.Time)}  {location}"
            : PlayerFormat.RelativeTime(comment.Time);

        BodyText.Blocks.Clear();
        var body = new Paragraph();
        CommentRichText.Append(body.Inlines, comment.Content, comment.Emotes, BlueProbe.Foreground);
        BodyText.Blocks.Add(body);
        BodyText.Visibility = comment.Content.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        RenderAttitude(comment);
        ReplyButton.Visibility = _host?.Reply is not null ? Visibility.Visible : Visibility.Collapsed;
        DialogButton.Visibility = _host?.OpenDialog is not null && comment.IsReplyToReply && comment.RootId != 0 && comment.DialogId != 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        RenderPictures(comment.Pictures);
        RenderLabels(comment.Labels);
        RenderReplyBox(comment);
    }

    /// <summary>The like state or the reply count changed; the rest of the row stays as it is.</summary>
    private void OnCommentChanged()
    {
        if (_comment is { } comment)
        {
            RenderAttitude(comment);
            RenderReplyBox(comment);
        }
    }

    /// <summary>Like count and icons: filled brand_pink once the account liked or disliked the comment.</summary>
    private void RenderAttitude(VideoComment comment)
    {
        var rest = ThemeBrushes.Get(this, "Text3Brush");
        var active = ThemeBrushes.Get(this, "BrandPinkBrush");
        var liked = comment.Attitude == CommentAttitude.Liked;
        var disliked = comment.Attitude == CommentAttitude.Disliked;

        LikeText.Text = PlayerFormat.Count(comment.Like);
        LikeText.Visibility = comment.Like > 0 ? Visibility.Visible : Visibility.Collapsed;
        LikeText.Foreground = liked ? active : rest;
        LikeIcon.Stroke = liked ? active : rest;
        LikeIcon.Fill = liked ? active : null;
        DislikeIcon.Stroke = disliked ? active : rest;
        DislikeIcon.Fill = disliked ? active : null;
    }

    private void RenderPictures(IReadOnlyList<CommentPicture> pictures)
    {
        PictureHost.Children.Clear();
        PictureHost.Visibility = pictures.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (pictures.Count == 1)
        {
            var (width, height) = SinglePictureSize(pictures[0]);
            PictureHost.Children.Add(CreatePicture(pictures, 0, width, height));
            return;
        }

        StackPanel? row = null;
        for (var i = 0; i < pictures.Count; i++)
        {
            if (i % GridPictureColumns == 0)
            {
                row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = PictureGap };
                PictureHost.Children.Add(row);
            }
            row!.Children.Add(CreatePicture(pictures, i, GridPictureSize, GridPictureSize));
        }
    }

    /// <summary>
    /// A lone picture is 180 high when upright or square and fits 240 × 180 when wide; its aspect ratio is kept within
    /// 3:4 and 3:1, the excess being cropped.
    /// </summary>
    private static (double Width, double Height) SinglePictureSize(CommentPicture picture)
    {
        if (picture.Width <= 0 || picture.Height <= 0)
        {
            return (SinglePictureHeight, SinglePictureHeight);
        }
        var aspect = Math.Clamp((double)picture.Width / picture.Height, MinPictureAspect, MaxPictureAspect);
        var width = Math.Min(SinglePictureMaxWidth, SinglePictureHeight * aspect);
        return (Math.Round(width), Math.Round(width / aspect));
    }

    private Grid CreatePicture(IReadOnlyList<CommentPicture> pictures, int index, double width, double height)
    {
        var picture = pictures[index];
        var frame = ZoomCursor.Apply(new Grid
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(6),
            Background = FillProbe.Foreground,
        });
        frame.Tapped += (_, e) =>
        {
            e.Handled = true;
            _host?.ShowPictures(pictures, index);
        };
        if (Uri.TryCreate(picture.Url, UriKind.Absolute, out var uri))
        {
            frame.Children.Add(new Image
            {
                Source = new BitmapImage(uri),
                Stretch = Stretch.UniformToFill,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        return frame;
    }

    private void RenderLabels(IReadOnlyList<string> labels)
    {
        LabelHost.Children.Clear();
        LabelHost.Visibility = labels.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var label in labels)
        {
            LabelHost.Children.Add(new Border
            {
                Height = 22,
                Padding = new Thickness(6, 0, 6, 0),
                CornerRadius = new CornerRadius(4),
                Background = FillProbe.Foreground,
                Child = new TextBlock
                {
                    FontSize = 13,
                    Foreground = Text2Probe.Foreground,
                    Text = label,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            });
        }
    }

    /// <summary>
    /// The reply box previews replies from the list response only; the entry link appears when the comment has more
    /// replies than the box previews.
    /// </summary>
    private void RenderReplyBox(VideoComment comment)
    {
        PreviewHost.Children.Clear();
        var canOpen = _host?.OpenReplies is not null;
        List<VideoComment> previews = canOpen ? [.. comment.Replies.Take(MaxPreviewReplies)] : [];
        var hasLink = canOpen && comment.ReplyCount > previews.Count;
        ReplyBox.Visibility = previews.Count > 0 || hasLink ? Visibility.Visible : Visibility.Collapsed;
        PreviewHost.Visibility = previews.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ReplyLink.Visibility = hasLink ? Visibility.Visible : Visibility.Collapsed;
        ReplyLink.Text = comment.ReplyEntryText ?? $"共{comment.ReplyCount}条回复";

        foreach (var reply in previews)
        {
            var line = new RichTextBlock
            {
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                IsTextSelectionEnabled = false,
                LineHeight = 22,
                LineStackingStrategy = LineStackingStrategy.MaxHeight,
                MaxLines = 2,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.Wrap,
            };
            var paragraph = new Paragraph();
            paragraph.Inlines.Add(new Run { Text = reply.UserName, FontWeight = FontWeights.Normal, Foreground = Text2Probe.Foreground });
            // A reply to another reply already starts with "回复 @name :", which takes the place of the colon.
            paragraph.Inlines.Add(new Run { Text = CommentRichText.HasReplyPrefix(reply.Content) ? " " : " : " });
            CommentRichText.Append(paragraph.Inlines, reply.Content, reply.Emotes, BlueProbe.Foreground);
            line.Blocks.Add(paragraph);
            PreviewHost.Children.Add(line);
        }
    }

    private static Color? ParseColor(string? hex)
    {
        if (hex is not { Length: 7 } || hex[0] != '#'
            || !uint.TryParse(hex.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out var rgb))
        {
            return null;
        }
        return Color.FromArgb(0xFF, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }

    private void OnReplyBoxTapped(object sender, TappedRoutedEventArgs e)
    {
        if (_comment is { } comment)
        {
            _host?.OpenReplies?.Invoke(comment);
        }
    }

    private void OnLikeClick(object sender, RoutedEventArgs e)
    {
        if (_comment is { } comment && _host is { } host)
        {
            _ = host.Actions.ToggleLikeAsync(comment);
        }
    }

    private void OnDislikeClick(object sender, RoutedEventArgs e)
    {
        if (_comment is { } comment && _host is { } host)
        {
            _ = host.Actions.ToggleDislikeAsync(comment);
        }
    }

    private void OnReplyClick(object sender, RoutedEventArgs e)
    {
        if (_comment is { } comment)
        {
            _host?.Reply?.Invoke(comment);
        }
    }

    private void OnDialogClick(object sender, RoutedEventArgs e)
    {
        if (_comment is { } comment)
        {
            _host?.OpenDialog?.Invoke(comment);
        }
    }

    private void OnMoreClick(object sender, RoutedEventArgs e)
    {
        if (_comment is not { } comment || _host is not { } host)
        {
            return;
        }
        _menuOpen = true;
        UpdateMoreButton();
        host.ShowMenu(comment, MoreButton, () =>
        {
            // The row may show another comment by now.
            if (ReferenceEquals(_comment, comment))
            {
                _menuOpen = false;
                UpdateMoreButton();
            }
        });
    }

    private void OnPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _hovered = true;
        UpdateMoreButton();
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        _hovered = false;
        UpdateMoreButton();
    }

    private void UpdateMoreButton() => MoreButton.Opacity = _hovered || _menuOpen ? 1 : 0;
}
