using BiliNative.App.Models;
using BiliNative.App.Services;
using BiliNative.Network.Media;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace BiliNative.App.Controls;

/// <summary>
/// User card of the search results: avatar, name with its keyword match highlighted, level, fan and video counts,
/// signature and the follow button. The avatar and the name open the user; the button asks to follow or unfollow.
/// </summary>
internal sealed partial class SearchUserCard : UserControl
{
    private const int AvatarDecodeSize = 136;
    private const double LevelBadgeSpace = 44;

    private SearchUserItem? _item;

    public SearchUserCard()
    {
        InitializeComponent();
        ThemeBrushes.Track(this, () => Render());
    }

    /// <summary>Raised when the avatar or the name is clicked.</summary>
    public event Action<SearchUserItem>? Invoked;

    /// <summary>Raised when the follow button is clicked.</summary>
    public event Action<SearchUserItem>? FollowRequested;

    public void Bind(SearchUserItem item)
    {
        Unbind();
        _item = item;
        item.Changed += Render;

        var user = item.User;
        var face = string.IsNullOrEmpty(user.FaceUrl)
            ? "ms-appx:///Assets/Images/avatar-default.png"
            : BiliImageUrl.Resize(user.FaceUrl, AvatarDecodeSize, AvatarDecodeSize);
        Avatar.Fill = Uri.TryCreate(face, UriKind.Absolute, out var uri)
            ? new ImageBrush
            {
                ImageSource = new BitmapImage(uri) { DecodePixelWidth = AvatarDecodeSize, DecodePixelType = DecodePixelType.Logical },
                Stretch = Stretch.UniformToFill,
            }
            : null;

        if (user.NameSegments.Any(segment => segment.IsHighlighted))
        {
            HighlightedText.Apply(NameText, user.NameSegments);
        }
        else
        {
            NameText.Text = user.Name;
        }
        NameText.ClearValue(TextBlock.ForegroundProperty);
        LevelBadge.Visibility = user.Level > 0 ? Visibility.Visible : Visibility.Collapsed;
        LevelText.Text = $"LV{user.Level}";
        SignText.Text = user.VerifyDescription ?? user.Signature;
        Render();
    }

    public void Unbind()
    {
        if (_item is { } item)
        {
            item.Changed -= Render;
        }
        _item = null;
        Avatar.Fill = null;
    }

    private void Render()
    {
        if (_item is not { } item)
        {
            return;
        }
        StatText.Text = $"粉丝：{VideoCard.FormatCount(item.Fans)} · 视频：{VideoCard.FormatCount(item.User.Videos)}";

        // The logged-in account cannot follow itself.
        FollowButton.Visibility = AccountService.Profile?.Mid == item.Mid ? Visibility.Collapsed : Visibility.Visible;
        FollowButton.Content = item.IsFollowing ? "已关注" : "+ 关注";
        var style = (Style)Resources[item.IsFollowing ? "BiliButtonStyle" : "BiliPinkButtonStyle"];
        if (!ReferenceEquals(FollowButton.Style, style))
        {
            FollowButton.Style = style;
        }
    }

    // The name gives way to the level badge beside it.
    private void OnInfoSizeChanged(object sender, SizeChangedEventArgs e)
        => NameText.MaxWidth = Math.Max(0, e.NewSize.Width - LevelBadgeSpace);

    private void OnOpenTapped(object sender, TappedRoutedEventArgs e)
    {
        if (_item is { } item)
        {
            Invoked?.Invoke(item);
        }
    }

    private void OnFollowClick(object sender, RoutedEventArgs e)
    {
        if (_item is { } item)
        {
            FollowRequested?.Invoke(item);
        }
    }

    private void OnNamePointerEntered(object sender, PointerRoutedEventArgs e)
        => NameText.Foreground = ThemeBrushes.Get(this, "BrandPinkBrush");

    private void OnNamePointerExited(object sender, PointerRoutedEventArgs e)
        => NameText.ClearValue(TextBlock.ForegroundProperty);
}
