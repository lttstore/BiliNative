using BiliNative.App.Services;
using BiliNative.Network.Media;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace BiliNative.App.Controls.Dynamic;

/// <summary>
/// A dynamic card (docs/ui-spec/02-main-window.md section 10): padding 20 20 0, radius 6, white; the author row (avatar
/// 40, name 14px / 600, time line 12px text3), the body and the 56 high action bar with 转发 / 评论 / 点赞, each 80 wide
/// with 40 between them. Forward and comment counts are shown only; the like toggles the account's like.
/// </summary>
internal sealed partial class DynamicCard : UserControl
{
    private const double AvatarSize = 40;
    private const int AvatarDecodeSize = 80;
    private const string ForwardIcon = "M 11.5 4 L 17.5 9.5 L 11.5 15 V 11.8 C 7.5 11.8 4.8 13.2 2.8 16 C 3.4 11.4 6.2 8.2 11.5 7.4 Z";
    private const string CommentIcon = "M 10 3.5 C 14.4 3.5 18 6.1 18 9.4 C 18 12.7 14.4 15.3 10 15.3 C 9.2 15.3 8.5 15.2 7.8 15.1 L 4.5 17.1 L 5.1 13.8 C 3.1 12.8 2 11.2 2 9.4 C 2 6.1 5.6 3.5 10 3.5 Z";
    private const string LikeIcon = "M 6.5 8.75 L 9.6 2.9 C 11 2.9 11.9 4 11.6 5.4 L 11.2 7.9 H 15.6 C 16.75 7.9 17.55 8.9 17.35 10 L 16.2 15.6 C 16 16.5 15.25 17.1 14.4 17.1 H 6.5 Z M 6.5 8.75 H 3.1 V 17.1 H 6.5";

    private readonly Border _root;
    private readonly Ellipse _avatar = new() { Width = AvatarSize, Height = AvatarSize };
    private readonly TextBlock _name = new()
    {
        FontSize = 14,
        LineHeight = 17.5,
        LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
        FontWeight = FontWeights.SemiBold,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    private readonly TextBlock _pinned = new()
    {
        Text = "置顶",
        FontSize = 12,
        Margin = new Thickness(6, 0, 0, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed,
    };

    private readonly TextBlock _time = new()
    {
        FontSize = 12,
        LineHeight = 16,
        LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
        Margin = new Thickness(0, 4, 0, 0),
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    private readonly StackPanel _body = new() { Spacing = 10, Margin = new Thickness(0, 16, 0, 0) };
    private readonly (Path Icon, TextBlock Text) _forward = StatParts(ForwardIcon);
    private readonly (Path Icon, TextBlock Text) _comment = StatParts(CommentIcon);
    private readonly (Path Icon, TextBlock Text) _like = StatParts(LikeIcon);
    private readonly Button _likeButton;
    private bool _likeHover;
    private DynamicEntry? _entry;
    private double _renderScale;

    public DynamicCard()
    {
        _likeButton = new Button
        {
            Style = (Style)Application.Current.Resources["BiliBareButtonStyle"],
            Width = 80,
            Height = 36,
            IsTabStop = false,
            Content = StatContent(_like),
        };
        HandCursor.Apply(_likeButton);
        _likeButton.Click += OnLikeClick;
        _likeButton.PointerEntered += (_, _) => { _likeHover = true; UpdateLike(); };
        _likeButton.PointerExited += (_, _) => { _likeHover = false; UpdateLike(); };

        // The avatar and the name open the author's space.
        HandCursor.Apply(_avatar).Tapped += OnAuthorTapped;
        HandCursor.Apply(_name).Tapped += OnAuthorTapped;

        var nameRow = new StackPanel { Orientation = Orientation.Horizontal };
        nameRow.Children.Add(_name);
        nameRow.Children.Add(_pinned);
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        names.Children.Add(nameRow);
        names.Children.Add(_time);
        var author = new Grid();
        author.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        author.ColumnDefinitions.Add(new ColumnDefinition());
        author.Children.Add(_avatar);
        Grid.SetColumn(names, 1);
        author.Children.Add(names);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 40,
        };
        actions.Children.Add(new Border { Width = 80, Height = 36, Child = StatContent(_forward) });
        actions.Children.Add(new Border { Width = 80, Height = 36, Child = StatContent(_comment) });
        actions.Children.Add(_likeButton);
        var actionBar = new Grid { Height = 56, Padding = new Thickness(0, 10, 0, 10), Children = { actions } };

        var stack = new StackPanel();
        stack.Children.Add(author);
        stack.Children.Add(_body);
        stack.Children.Add(actionBar);
        _root = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(20, 20, 20, 0),
            Child = stack,
        };
        Content = _root;
        ThemeBrushes.Track(this, () => Render());
        // A card is bound before it enters the tree; the pictures are requested again once the display scale is known.
        Loaded += (_, _) =>
        {
            XamlRoot.Changed += OnXamlRootChanged;
            RenderIfScaleChanged();
        };
        Unloaded += (_, _) =>
        {
            if (XamlRoot is { } root)
            {
                root.Changed -= OnXamlRootChanged;
            }
        };
    }

    public void Bind(DynamicEntry entry)
    {
        _entry = entry;
        Render();
    }

    public void Unbind()
    {
        _entry = null;
        _body.Children.Clear();
        _avatar.Fill = null;
        _likeHover = false;
    }

    private void Render()
    {
        if (_entry is not { } entry)
        {
            return;
        }
        var item = entry.Item;
        _root.Background = Brush("Bg1Brush");
        _name.Text = item.Author.Name;
        // VIP names are pink.
        _name.Foreground = Brush(item.Author.NameColor is null ? "Text1Brush" : "BrandPinkBrush");
        _pinned.Foreground = Brush("BrandPinkBrush");
        _pinned.Visibility = item.IsPinned ? Visibility.Visible : Visibility.Collapsed;
        _time.Text = item.Author.PublishText;
        _time.Foreground = Brush("Text3Brush");

        var face = item.Author.FaceUrl.Length > 0
            ? BiliImageUrl.Resize(item.Author.FaceUrl, AvatarDecodeSize, AvatarDecodeSize)
            : "ms-appx:///Assets/Images/avatar-default.png";
        _avatar.Fill = Uri.TryCreate(face, UriKind.Absolute, out var uri)
            ? new ImageBrush
            {
                ImageSource = new BitmapImage(uri) { DecodePixelWidth = AvatarDecodeSize, DecodePixelType = DecodePixelType.Logical },
                Stretch = Stretch.UniformToFill,
            }
            : Brush("GraphBgRegularBrush");
        _avatar.Stroke = Brush("LineLightBrush");
        _avatar.StrokeThickness = 1;

        _body.Children.Clear();
        _renderScale = XamlRoot?.RasterizationScale ?? 0;
        new DynamicCardContent(this).Build(_body, entry);

        SetStat(_forward, item.Stat.Forward, "转发");
        SetStat(_comment, item.Stat.Comment, "评论");
        UpdateLike();
    }

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => RenderIfScaleChanged();

    private void RenderIfScaleChanged()
    {
        if (XamlRoot is { } root && root.RasterizationScale != _renderScale)
        {
            Render();
        }
    }

    private void SetStat((Path Icon, TextBlock Text) stat, long count, string label)
    {
        stat.Text.Text = count > 0 ? VideoCard.FormatCount(count) : label;
        stat.Text.Foreground = Brush("Text2Brush");
        stat.Icon.Stroke = Brush("Text2Brush");
        stat.Icon.Fill = null;
    }

    private void UpdateLike()
    {
        if (_entry is not { } entry)
        {
            return;
        }
        _like.Text.Text = entry.LikeCount > 0 ? VideoCard.FormatCount(entry.LikeCount) : "点赞";
        var active = entry.IsLiked || _likeHover;
        var brush = Brush(active ? "BrandPinkBrush" : "Text2Brush");
        _like.Text.Foreground = brush;
        _like.Icon.Stroke = brush;
        _like.Icon.Fill = entry.IsLiked ? brush : null;
    }

    private void OnAuthorTapped(object sender, TappedRoutedEventArgs e)
    {
        if (_entry is { Item.Author.Mid: > 0 and var mid })
        {
            e.Handled = true;
            DynamicActions.OpenSpace(mid);
        }
    }

    private async void OnLikeClick(object sender, RoutedEventArgs e)
    {
        if (_entry is not { IsLikePending: false } entry || entry.Item.Id.Length == 0)
        {
            return;
        }
        if (!await AccountService.RequireLoginAsync(this))
        {
            return;
        }

        var like = !entry.IsLiked;
        entry.IsLikePending = true;
        entry.IsLiked = like;
        entry.LikeCount = Math.Max(0, entry.LikeCount + (like ? 1 : -1));
        UpdateIfShown(entry);
        try
        {
            await App.Bili.Dynamic.SetLikeAsync(entry.Item.Id, like);
        }
        catch (Exception ex)
        {
            AppLog.Write("dynamic", $"like failed: {ex.Message}");
            entry.IsLiked = !like;
            entry.LikeCount = Math.Max(0, entry.LikeCount + (like ? -1 : 1));
            UpdateIfShown(entry);
            BiliToast.Show(this, await ApiErrors.FailureMessageAsync(ex, like ? "点赞失败，请重试" : "取消点赞失败，请重试"));
        }
        finally
        {
            entry.IsLikePending = false;
        }
    }

    // The card may have been recycled for another dynamic while the request ran.
    private void UpdateIfShown(DynamicEntry entry)
    {
        if (ReferenceEquals(_entry, entry))
        {
            UpdateLike();
        }
    }

    private Brush Brush(string key) => ThemeBrushes.Get(this, key);

    // Path data in a 20x20 box; the markup parser turns the mini-language into a geometry.
    private static (Path Icon, TextBlock Text) StatParts(string data) => (
        (Path)XamlReader.Load(
            "<Path xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Width=\"20\" Height=\"20\" "
            + "StrokeThickness=\"1.5\" StrokeLineJoin=\"Round\" StrokeStartLineCap=\"Round\" StrokeEndLineCap=\"Round\" "
            + $"VerticalAlignment=\"Center\" Data=\"{data}\" />"),
        new TextBlock { FontSize = 13, VerticalAlignment = VerticalAlignment.Center });

    private static StackPanel StatContent((Path Icon, TextBlock Text) parts)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        panel.Children.Add(parts.Icon);
        panel.Children.Add(parts.Text);
        return panel;
    }
}
