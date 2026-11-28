using BiliNative.App.Controls;
using BiliNative.App.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace BiliNative.App.Pages.Mine;

/// <summary>User card and 大会员 status block at the top of the 我的 page.</summary>
public sealed partial class MineUserCard : UserControl
{
    private MineProfile _profile = MineProfile.LoggedOut;

    public MineUserCard()
    {
        InitializeComponent();
        Profile = MineProfile.LoggedOut;
    }

    public MineProfile Profile
    {
        get => _profile;
        set
        {
            _profile = value;
            Apply();
        }
    }

    private void Apply()
    {
        var uri = _profile.IsLoggedIn && _profile.AvatarUri is { Length: > 0 } avatar
            ? avatar
            : "ms-appx:///Assets/Images/avatar-default.png";
        Avatar.Fill = new ImageBrush
        {
            ImageSource = new BitmapImage(new Uri(uri)) { DecodePixelWidth = 136, DecodePixelType = DecodePixelType.Logical },
            Stretch = Stretch.UniformToFill,
        };

        NameText.Text = _profile.IsLoggedIn ? _profile.Name : "点击登录";
        var clickable = !_profile.IsLoggedIn || Services.AccountService.IsProfilePending;
        HandCursor.SetIsEnabled(NameText, clickable);
        HandCursor.SetIsEnabled(Avatar, clickable);
        NameText.FontWeight = Microsoft.UI.Text.FontWeights.Medium;
        LevelBadge.Visibility = _profile.IsLoggedIn && _profile.Level > 0 ? Visibility.Visible : Visibility.Collapsed;
        LevelText.Text = $"LV{_profile.Level}";
        VipBadge.Visibility = _profile.IsLoggedIn && _profile.IsVip ? Visibility.Visible : Visibility.Collapsed;
        VipStatusText.Text = !_profile.IsLoggedIn
            ? "大会员状态：-"
            : _profile.IsVip && _profile.VipExpiresAt is { } expires
                ? $"大会员到期：{expires.ToLocalTime():yyyy-MM-dd}"
                : _profile.IsVip ? "大会员状态：生效中" : "大会员状态：无";

        BCoinText.Text = _profile.IsLoggedIn ? _profile.BCoin : "-";
        CoinText.Text = _profile.IsLoggedIn ? _profile.Coin : "-";
        DynamicText.Text = _profile.Dynamic;
        FollowingText.Text = _profile.Following;
        FollowerText.Text = _profile.Follower;
    }

    private void OnLoginTapped(object sender, TappedRoutedEventArgs e)
    {
        if (!_profile.IsLoggedIn)
        {
            _ = Services.AccountService.RequireLoginAsync(this);
        }
        else if (Services.AccountService.IsProfilePending)
        {
            _ = RetryProfileAsync();
        }
    }

    private async Task RetryProfileAsync()
    {
        if (await Services.AccountService.RefreshAsync() is { } reason)
        {
            BiliToast.Show(this, $"账号信息加载失败：{reason}");
        }
    }

    /// <summary>
    /// Opens the page behind a number or link (its Tag): 空间 opens the account's space page, the others their web
    /// page in the default browser. They ask for a login first and open once it succeeds.
    /// </summary>
    private async void OnLinkTapped(object sender, TappedRoutedEventArgs e)
    {
        var target = (string)((FrameworkElement)sender).Tag;
        if (!await Services.AccountService.RequireLoginAsync(this) || Services.AccountService.Profile is not { } profile)
        {
            return;
        }
        if (target == "Space")
        {
            Navigation.SpaceNavigation.Open(profile.Mid);
            return;
        }
        var space = $"https://space.bilibili.com/{profile.Mid}";
        var url = target switch
        {
            "Dynamic" => space + "/dynamic",
            "Following" => space + "/fans/follow",
            "Follower" => space + "/fans/fans",
            "Coin" => "https://account.bilibili.com/account/coin",
            "BCoin" => "https://pay.bilibili.com/",
            _ => space,
        };
        await Windows.System.Launcher.LaunchUriAsync(new Uri(url));
    }

    private static TextBlock? ValueOf(object sender)
        => sender as TextBlock ?? (sender as StackPanel)?.Children.OfType<TextBlock>().FirstOrDefault();

    private void OnStatPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (ValueOf(sender) is { } value)
        {
            value.Foreground = ThemeBrushes.Get(this, "BrandPinkBrush");
        }
    }

    private void OnStatPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (ValueOf(sender) is { } value)
        {
            var coin = ReferenceEquals(value, BCoinText) || ReferenceEquals(value, CoinText);
            value.Foreground = ThemeBrushes.Get(this, coin ? "Text3Brush" : "Text1Brush");
        }
    }

    private void OnSpacePointerEntered(object sender, PointerRoutedEventArgs e)
    {
        var pink = ThemeBrushes.Get(this, "BrandPinkBrush");
        SpaceText.Foreground = pink;
        SpaceChevron.Stroke = pink;
    }

    private void OnSpacePointerExited(object sender, PointerRoutedEventArgs e)
    {
        var muted = ThemeBrushes.Get(this, "Text3Brush");
        SpaceText.Foreground = muted;
        SpaceChevron.Stroke = muted;
    }
}
