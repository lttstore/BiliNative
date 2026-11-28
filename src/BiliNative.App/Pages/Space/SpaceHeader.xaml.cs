using BiliNative.App.Controls;
using BiliNative.Network.Media;
using BiliNative.Network.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace BiliNative.App.Pages.Space;

/// <summary>What the space header shows: the profile and the counters that could be loaded (null ones show "-").</summary>
/// <param name="VideoViews">Total views of the uploads; null hides the 播放 counter.</param>
internal sealed record SpaceHeaderInfo(SpaceProfile Profile, long? Following, long? Follower, long? Likes, long? VideoViews);

/// <summary>
/// Header of the space page: avatar, name with level and 大会员 badges, official verification, signature, account
/// notice, the 关注 / 粉丝 / 获赞 / 播放 counters and the follow button. Shows a skeleton while loading and a retry
/// when the profile could not be loaded.
/// </summary>
internal sealed partial class SpaceHeader : UserControl
{
    private const int AvatarDecodeSize = 136;
    private const double BadgeSpace = 120;
    private const string EmptySignature = "这个人很神秘，什么都没有写";

    private SpaceHeaderInfo? _info;

    public SpaceHeader()
    {
        InitializeComponent();
        SkeletonAvatar.Fill = SkeletonShimmer.Brush;
        SkeletonLines.Children.Add(Bar(140, 20));
        SkeletonLines.Children.Add(Bar(220, 14));
        SkeletonLines.Children.Add(Bar(320, 14));
        ActualThemeChanged += (_, _) => ApplyOfficialColor();
        ShowLoading();
    }

    /// <summary>Raised when the follow button is clicked.</summary>
    public event Action? FollowRequested;

    /// <summary>Raised when the retry button of the failure state is clicked.</summary>
    public event Action? RetryRequested;

    /// <summary>True while the skeleton is shown.</summary>
    public bool IsLoading => SkeletonContent.Visibility == Visibility.Visible;

    public void ShowLoading() => SetState(loading: true, failed: false);

    public void ShowFailed() => SetState(loading: false, failed: true);

    public void Show(SpaceHeaderInfo info)
    {
        _info = info;
        var profile = info.Profile;
        var face = string.IsNullOrEmpty(profile.FaceUrl)
            ? "ms-appx:///Assets/Images/avatar-default.png"
            : BiliImageUrl.Resize(profile.FaceUrl, AvatarDecodeSize, AvatarDecodeSize);
        Avatar.Fill = Uri.TryCreate(face, UriKind.Absolute, out var uri)
            ? new ImageBrush
            {
                ImageSource = new BitmapImage(uri) { DecodePixelWidth = AvatarDecodeSize, DecodePixelType = DecodePixelType.Logical },
                Stretch = Stretch.UniformToFill,
            }
            : null;

        NameText.Text = profile.Name;
        LevelBadge.Visibility = profile.Level > 0 ? Visibility.Visible : Visibility.Collapsed;
        LevelText.Text = profile.IsSeniorMember ? $"LV{profile.Level}+" : $"LV{profile.Level}";
        VipBadge.Visibility = profile.VipLabel is null ? Visibility.Collapsed : Visibility.Visible;
        VipText.Text = profile.VipLabel ?? string.Empty;

        OfficialRow.Visibility = profile.OfficialKind is null ? Visibility.Collapsed : Visibility.Visible;
        OfficialText.Text = profile.OfficialTitle;
        ToolTipService.SetToolTip(OfficialText, string.IsNullOrEmpty(profile.OfficialTitle) ? null : profile.OfficialTitle);
        ApplyOfficialColor();

        SignText.Text = profile.Signature.Length > 0 ? profile.Signature : EmptySignature;
        NoticeHost.Visibility = profile.Notice is null ? Visibility.Collapsed : Visibility.Visible;
        NoticeText.Text = profile.Notice ?? string.Empty;

        FollowingText.Text = Format(info.Following);
        FollowerText.Text = Format(info.Follower);
        LikesText.Text = Format(info.Likes);
        var hasViews = info.VideoViews is not null;
        ViewsColumn.Visibility = hasViews ? Visibility.Visible : Visibility.Collapsed;
        LikesDivider.Visibility = hasViews ? Visibility.Visible : Visibility.Collapsed;
        ViewsText.Text = Format(info.VideoViews);

        SetState(loading: false, failed: false);
    }

    /// <summary>Shows or hides the follow button and sets its state (已关注 in the plain style, + 关注 in pink).</summary>
    public void SetFollow(bool visible, bool following)
    {
        FollowButton.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        FollowButton.Content = following ? "已关注" : "+ 关注";
        var style = (Style)Resources[following ? "BiliButtonStyle" : "BiliPinkButtonStyle"];
        if (!ReferenceEquals(FollowButton.Style, style))
        {
            FollowButton.Style = style;
        }
    }

    /// <summary>Changes the follower counter by <paramref name="delta"/>, for a follow made here.</summary>
    public void AdjustFollowers(int delta)
    {
        if (_info is { Follower: { } follower } info)
        {
            _info = info with { Follower = Math.Max(0, follower + delta) };
            FollowerText.Text = Format(_info.Follower);
        }
    }

    private void SetState(bool loading, bool failed)
    {
        SkeletonContent.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        FailureContent.Visibility = failed ? Visibility.Visible : Visibility.Collapsed;
        ProfileContent.Visibility = loading || failed ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ApplyOfficialColor()
    {
        var organization = _info?.Profile.OfficialKind == SpaceOfficialKind.Organization;
        OfficialMark.Fill = ThemeBrushes.Get(this, organization ? "BrandBlueBrush" : "PayYellowBrush");
    }

    private static string Format(long? value) => value is { } count ? Controls.VideoCard.FormatCount(count) : "-";

    private static Border Bar(double width, double height) => new()
    {
        Width = width,
        Height = height,
        HorizontalAlignment = HorizontalAlignment.Left,
        CornerRadius = new CornerRadius(4),
        Background = SkeletonShimmer.Brush,
    };

    // The name gives way to the badges beside it.
    private void OnInfoSizeChanged(object sender, SizeChangedEventArgs e)
        => NameText.MaxWidth = Math.Max(0, e.NewSize.Width - BadgeSpace);

    private void OnFollowClick(object sender, RoutedEventArgs e) => FollowRequested?.Invoke();

    private void OnRetryClick(object sender, RoutedEventArgs e) => RetryRequested?.Invoke();
}
