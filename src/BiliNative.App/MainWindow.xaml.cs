using BiliNative.App.Controls;
using BiliNative.App.Navigation;
using BiliNative.App.Services;
using BiliNative.Network.Media;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using Windows.Graphics;

namespace BiliNative.App;

public sealed partial class MainWindow : Window
{
    private const double SidebarShortHeight = 740;
    private const int MinWidth = 1000;
    // The sidebar's top and bottom groups need about 640 at the short spacing; any lower and they overlap.
    private const int MinHeight = 660;

    private readonly List<FrameworkElement> _headerInteractive = [];
    private AppRoute? _currentRoute;
    private bool _currentAllowsBack;

    /// <summary>Modal popups open over this window.</summary>
    private int _modalCount;

    public MainWindow()
    {
        InitializeComponent();
        // The saved theme is applied before the first frame; without one the window follows the system theme.
        RootGrid.RequestedTheme = ResolveTheme(AppSettings.Current.ThemeValue);
        _uiSettings.ColorValuesChanged += (_, _) => DispatcherQueue.TryEnqueue(OnSystemThemeChanged);
        ConfigureWindow();

        RootGrid.SizeChanged += (_, _) => OnRootSizeChanged();
        RootGrid.Loaded += (_, _) =>
        {
            UpdateThemeButton();
            UpdateDragRegions();
        };
        RootGrid.ActualThemeChanged += (_, _) => UpdateThemeButton();
        UpdateThemeButton();

        SearchBox.FocusSink = SearchFocusSink;
        _ = new WindowKeyboardFocus(this, SearchFocusSink);
        SearchBox.StateChanged += (_, _) => OnSearchBoxStateChanged();
        SearchBox.QuerySubmitted += (_, keyword) => Navigate(AppRoutes.Search, new NavigationArgs(keyword));
        Header.SizeChanged += (_, _) => UpdateSearchBoxPosition();
        // Presses outside the search box end its editing; presses on non-focusable content do not move the focus.
        RootGrid.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnRootPointerPressed), true);
        Activated += (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated)
            {
                SearchBox.EndEditing();
            }
            else
            {
                Player.Tuning.PlaybackTuning.RefreshDriverSettings();
            }
        };

        _ = new BiliMenu(
            AvatarButton,
            MenuTrigger.Hover,
            () => AccountService.IsLoggedIn ? [new BiliMenuItem("退出登录", () => _ = LogoutAsync())] : [],
            112,
            MenuStyle.Compact);
        AccountService.Changed += UpdateAvatar;
        UpdateAvatar();
        ModalLayer.Changed += (root, opened) =>
        {
            if (root.Equals(RootGrid.XamlRoot))
            {
                _modalCount = Math.Max(0, _modalCount + (opened ? 1 : -1));
                UpdateDragRegions();
            }
        };

        RevealAfterFirstFrame();
        StartSplashTimeout();
        Navigate(AppRoutes.Home);
    }

    private void UpdateAvatar()
    {
        var profile = AccountService.Profile;
        var uri = profile?.FaceUrl is { Length: > 0 } face
            ? BiliImageUrl.Resize(face, 96, 96)
            : "ms-appx:///Assets/Images/avatar-default.png";
        AvatarImage.Fill = new Microsoft.UI.Xaml.Media.ImageBrush
        {
            ImageSource = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(uri)) { DecodePixelWidth = 64, DecodePixelType = Microsoft.UI.Xaml.Media.Imaging.DecodePixelType.Logical },
            Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill,
        };
        BiliToolTip.SetText(
            AvatarButton,
            profile is null ? "登录" : AccountService.IsProfilePending ? "账号信息加载失败，点击重试" : profile.Name);
    }

    /// <summary>
    /// Logged out: opens the login. Logged in: opens the account's space; while the profile is missing the click
    /// loads it again instead.
    /// </summary>
    private async void OnAvatarClick(object sender, RoutedEventArgs e)
    {
        if (AccountService.Profile is not { } profile)
        {
            _ = AccountService.RequireLoginAsync(AvatarButton);
        }
        else if (AccountService.IsProfilePending)
        {
            await RetryProfileAsync();
        }
        else
        {
            SpaceNavigation.Open(profile.Mid);
        }
    }

    private async Task RetryProfileAsync()
    {
        if (await AccountService.RefreshAsync() is { } reason)
        {
            BiliToast.Show(AvatarButton, $"账号信息加载失败：{reason}");
        }
    }

    private async Task LogoutAsync()
    {
        if (await BiliDialog.ConfirmAsync(AvatarButton, "确认退出登录吗？", "退出登录")
            && await AccountService.LogoutAsync() is { } reason)
        {
            BiliToast.Show(AvatarButton, $"退出登录失败：{reason}");
        }
    }

    public Frame Frame => ContentFrame;

    private void ConfigureWindow()
    {
        ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Collapsed;
        AppWindow.SetIcon(App.IconPath);

        var scale = GetDpiScale();
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = (int)(MinWidth * scale);
            presenter.PreferredMinimumHeight = (int)(MinHeight * scale);
        }

        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var width = Math.Min((int)(1400 * scale), area.Width);
        var height = Math.Min((int)(900 * scale), area.Height);
        _startBounds = new RectInt32(
            area.X + (area.Width - width) / 2,
            area.Y + (area.Height - height) / 2,
            width,
            height);
        AppWindow.MoveAndResize(_startBounds);

        AppWindow.Changed += (_, args) =>
        {
            if (args.DidPresenterChange || args.DidSizeChange)
            {
                UpdateMaximizeButton();
            }
        };

        // Presses on the drag areas never reach XAML; they still end the search box editing.
        var nonClient = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
        nonClient.PointerPressed += (_, _) => DispatcherQueue.TryEnqueue(OnCaptionPressed);
        nonClient.CaptionTapped += (_, _) => DispatcherQueue.TryEnqueue(() => EndSearchFromHeader(fromClient: false));
    }

    private double GetDpiScale() => NativeMethods.GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;

    #region Navigation

    public void Navigate(AppRoute route, NavigationArgs? args = null)
    {
        NavigationTransitionInfo transition = route.IsSubPage
            ? new SlideNavigationTransitionInfo { Effect = SlideNavigationTransitionEffect.FromRight }
            : new SuppressNavigationTransitionInfo();
        ContentFrame.Navigate(route.PageType, args ?? new NavigationArgs(), transition);
    }

    private void OnFrameNavigated(object sender, NavigationEventArgs e)
    {
        _currentRoute = AppRoutes.FromPageType(e.SourcePageType);
        _currentAllowsBack = e.Parameter is NavigationArgs { AllowGoBack: true };

        // Top-level destinations reset history so the back button only walks sub pages.
        if (_currentRoute is { IsSubPage: false } && !_currentAllowsBack)
        {
            ContentFrame.BackStack.Clear();
        }

        BackButton.IsEnabled = ContentFrame.CanGoBack && (_currentRoute?.IsSubPage == true || _currentAllowsBack);

        var section = _currentRoute?.Section ?? SidebarSection.None;
        NavHome.IsChecked = section == SidebarSection.Home;
        NavSelected.IsChecked = section == SidebarSection.Selected;
        NavDynamic.IsChecked = section == SidebarSection.Dynamic;
        NavMine.IsChecked = section == SidebarSection.Mine;
        UpdateSettingsButtonState();

        // The result page keeps the box in its active form and shows the searched keyword.
        var onSearchPage = _currentRoute == AppRoutes.Search;
        if (onSearchPage && e.Parameter is NavigationArgs { Parameter: string keyword })
        {
            SearchBox.Text = keyword;
        }
        SearchBox.KeepExpanded = onSearchPage;
        UpdateVideoHole(_currentRoute == AppRoutes.Selected);

        ReleaseSearchGuard();
        _headerInteractive.Clear();
        if (e.Content is IShellPage shellPage)
        {
            HeaderSlot.Content = shellPage.HeaderContent;
            foreach (var element in shellPage.HeaderInteractiveElements)
            {
                _headerInteractive.Add(element);
                element.SizeChanged += (_, _) => UpdateDragRegions();
            }
        }
        else
        {
            HeaderSlot.Content = null;
        }
        UpdateDragRegions();
    }

    private Player.TransparentBackdrop? _videoBackdrop;

    /// <summary>
    /// The 精选 page plays video on a native surface below the XAML layer, which shows only where nothing in the
    /// window paints: the window background and the system backdrop give way while it is shown, and the page paints
    /// the background around its video itself. The header then has no bottom line.
    /// </summary>
    private void UpdateVideoHole(bool open)
    {
        WindowBackground.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        Header.BorderThickness = new Thickness(0, 0, 0, open ? 0 : 1);
        if (open)
        {
            SystemBackdrop = _videoBackdrop ??= new Player.TransparentBackdrop();
        }
        else if (SystemBackdrop is not null)
        {
            SystemBackdrop = null;
        }
    }

    private void OnSettingsButtonLoaded(object sender, RoutedEventArgs e) => UpdateSettingsButtonState();

    /// <summary>The settings icon stays brand_pink while the settings page is shown.</summary>
    private void UpdateSettingsButtonState()
        => VisualStateManager.GoToState(SettingsButton, _currentRoute?.Section == SidebarSection.Settings ? "Selected" : "Unselected", true);

    private void OnNavItemClick(object sender, RoutedEventArgs e)
    {
        var item = (RadioButton)sender;
        AppRoute target = item == NavSelected ? AppRoutes.Selected
            : item == NavDynamic ? AppRoutes.Dynamic
            : item == NavMine ? AppRoutes.Mine
            : AppRoutes.Home;
        if (_currentRoute != target)
        {
            Navigate(target);
        }
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        if (ContentFrame.CanGoBack)
        {
            ContentFrame.GoBack(new SlideNavigationTransitionInfo { Effect = SlideNavigationTransitionEffect.FromLeft });
        }
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        if (_currentRoute != AppRoutes.Settings)
        {
            Navigate(AppRoutes.Settings);
        }
    }

    private async void OnGameClick(object sender, RoutedEventArgs e)
        => await Windows.System.Launcher.LaunchUriAsync(new Uri("https://game.bilibili.com/platform/"));

    private async void OnUploadClick(object sender, RoutedEventArgs e)
        => await Windows.System.Launcher.LaunchUriAsync(new Uri("https://member.bilibili.com/platform/upload/video/frame"));

    private async void OnMessageClick(object sender, RoutedEventArgs e)
        => await Windows.System.Launcher.LaunchUriAsync(new Uri("https://message.bilibili.com/"));

    #endregion

    #region Theme

    private static readonly TimeSpan ThemeFadeDuration = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan ThemeIconDuration = TimeSpan.FromMilliseconds(250);
    // Kept for the window's lifetime: ColorValuesChanged stops firing once the instance is collected.
    private readonly Windows.UI.ViewManagement.UISettings _uiSettings = new();
    private bool _themeSwitching;

    /// <summary>Raised after the theme preference (跟随系统, 浅色 or 深色) changes.</summary>
    public event Action? ThemePreferenceChanged;

    /// <summary>
    /// Applies a theme preference: <see cref="ElementTheme.Default"/> follows the system theme, including later
    /// system changes; the others fix the theme.
    /// </summary>
    public void SetThemePreference(ElementTheme preference) => _ = SwitchThemeAsync(preference);

    // The sidebar button switches to the other theme and fixes it, whether or not the system theme was followed.
    private void OnThemeClick(object sender, RoutedEventArgs e)
        => _ = SwitchThemeAsync(RootGrid.ActualTheme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark);

    private ElementTheme ResolveTheme(ElementTheme preference)
        => preference == ElementTheme.Default ? SystemTheme() : preference;

    /// <summary>
    /// The system app theme, read from the system background colour. The app theme cannot be used: it is fixed at
    /// launch, and to the saved theme when one was saved.
    /// </summary>
    private ElementTheme SystemTheme()
    {
        var background = _uiSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Background);
        return background.R + background.G + background.B < 384 ? ElementTheme.Dark : ElementTheme.Light;
    }

    private void OnSystemThemeChanged()
    {
        if (AppSettings.Current.ThemeValue == ElementTheme.Default && RootGrid.RequestedTheme != SystemTheme())
        {
            _ = SwitchThemeAsync(ElementTheme.Default);
        }
    }

    /// <summary>
    /// The button offers the other theme: the sun (浅色模式) while dark, the moon (深色模式) while light.
    /// Follows the actual theme, so a window that starts with the system theme shows the right icon too.
    /// </summary>
    private void UpdateThemeButton()
    {
        var dark = RootGrid.ActualTheme == ElementTheme.Dark;
        ThemeButton.Tag = dark ? "SidebarThemeLight" : "SidebarThemeDark";
        BiliToolTip.SetText(ThemeButton, dark ? "浅色模式" : "深色模式");
    }

    /// <summary>
    /// Saves <paramref name="preference"/> and switches to the theme it resolves to behind a snapshot of the current
    /// window, then fades the snapshot out so backgrounds and text cross-fade instead of flipping; the new button icon
    /// turns in at the same time.
    /// </summary>
    private async Task SwitchThemeAsync(ElementTheme preference)
    {
        if (AppSettings.Current.ThemeValue != preference)
        {
            AppSettings.Current.ThemeValue = preference;
            AppSettings.Current.Save();
            ThemePreferenceChanged?.Invoke();
        }

        var theme = ResolveTheme(preference);
        // A switch already running picks up the new preference when it finishes.
        if (_themeSwitching || RootGrid.RequestedTheme == theme)
        {
            return;
        }

        _themeSwitching = true;
        try
        {
            try
            {
                var snapshot = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
                await snapshot.RenderAsync(RootGrid);
                ThemeSnapshot.Source = snapshot;
                ThemeSnapshot.Opacity = 1;
                ThemeSnapshot.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                // Without a snapshot the theme still switches, only without the cross-fade.
                AppLog.Write("theme", $"snapshot failed: {ex.Message}");
            }

            RootGrid.RequestedTheme = theme;
            UpdateThemeButton();
            AnimateThemeIcon();

            if (ThemeSnapshot.Visibility == Visibility.Visible)
            {
                var fade = new DoubleAnimation
                {
                    From = 1,
                    To = 0,
                    Duration = ThemeFadeDuration,
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
                };
                Storyboard.SetTarget(fade, ThemeSnapshot);
                Storyboard.SetTargetProperty(fade, "Opacity");
                var board = new Storyboard { Children = { fade } };
                var done = new TaskCompletionSource();
                board.Completed += (_, _) => done.TrySetResult();
                board.Begin();
                await done.Task;
            }
        }
        finally
        {
            ThemeSnapshot.Visibility = Visibility.Collapsed;
            ThemeSnapshot.Source = null;
            _themeSwitching = false;
        }

        // The preference or the system theme may have changed again while the cross-fade ran.
        if (RootGrid.RequestedTheme != ResolveTheme(AppSettings.Current.ThemeValue))
        {
            _ = SwitchThemeAsync(AppSettings.Current.ThemeValue);
        }
    }

    private void AnimateThemeIcon()
    {
        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
        var turn = new DoubleAnimation { From = -90, To = 0, Duration = ThemeIconDuration, EasingFunction = easing };
        Storyboard.SetTarget(turn, ThemeButtonRotation);
        Storyboard.SetTargetProperty(turn, "Angle");
        var appear = new DoubleAnimation { From = 0, To = 1, Duration = ThemeIconDuration, EasingFunction = easing };
        Storyboard.SetTarget(appear, ThemeButton);
        Storyboard.SetTargetProperty(appear, "Opacity");
        new Storyboard { Children = { turn, appear } }.Begin();
    }

    #endregion

    #region Splash

    /// <summary>The splash gives way after this long even when the first screen is still loading.</summary>
    private static readonly TimeSpan SplashTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan SplashFadeDuration = TimeSpan.FromMilliseconds(250);
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _splashTimer;

    /// <summary>Whether the startup splash still covers the window.</summary>
    public bool IsSplashShown { get; private set; } = true;

    private readonly TaskCompletionSource _splashDismissed = new();

    /// <summary>Completes once the startup splash starts fading out.</summary>
    public Task SplashDismissed => _splashDismissed.Task;

    /// <summary>Longest time the window waits off screen when its first frame does not arrive.</summary>
    private static readonly TimeSpan FirstFrameTimeout = TimeSpan.FromSeconds(3);
    private RectInt32 _startBounds;

    /// <summary>
    /// Until XAML renders its first frame the window would show as a blank solid rectangle. It opens off screen, where
    /// it still renders, and moves into place once the splash has been drawn, so the splash is the first thing seen.
    /// </summary>
    private void RevealAfterFirstFrame()
    {
        AppWindow.Move(new PointInt32(_startBounds.X - 40000, _startBounds.Y));
        var revealed = false;
        var timer = DispatcherQueue.CreateTimer();
        void Reveal()
        {
            if (!revealed)
            {
                revealed = true;
                timer.Stop();
                AppWindow.Move(new PointInt32(_startBounds.X, _startBounds.Y));
            }
        }
        timer.IsRepeating = false;
        timer.Interval = FirstFrameTimeout;
        timer.Tick += (_, _) => Reveal();
        timer.Start();

        // Rendering fires before a frame is composed: the second one follows a frame that already shows the splash.
        var frames = 0;
        void OnRendering(object? sender, object e)
        {
            if (++frames == 2)
            {
                Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= OnRendering;
                Reveal();
            }
        }
        SplashLayer.Loaded += (_, _) => Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += OnRendering;
    }

    private void StartSplashTimeout()
    {
        _splashTimer = DispatcherQueue.CreateTimer();
        _splashTimer.IsRepeating = false;
        _splashTimer.Interval = SplashTimeout;
        _splashTimer.Tick += (_, _) => DismissSplash();
        _splashTimer.Start();
    }

    /// <summary>Fades the startup splash out. The home feed calls this once its first screen is ready.</summary>
    public void DismissSplash()
    {
        if (!IsSplashShown)
        {
            return;
        }
        IsSplashShown = false;
        _splashDismissed.TrySetResult();
        _splashTimer?.Stop();
        _splashTimer = null;
        var fade = new DoubleAnimation
        {
            From = 1,
            To = 0,
            Duration = SplashFadeDuration,
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(fade, SplashLayer);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var board = new Storyboard { Children = { fade } };
        board.Completed += (_, _) => SplashLayer.Visibility = Visibility.Collapsed;
        board.Begin();
    }

    #endregion

    #region Search box

    private void OnSearchBoxStateChanged()
    {
        HeaderSearchMask.Opacity = SearchBox.IsEditing ? 1 : 0;
        HeaderSearchMask.IsHitTestVisible = SearchBox.IsEditing;
        UpdateSearchBoxPosition();
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _searchGuardTimer;
    private bool _searchGuardFromClient;

    private void OnRootPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(null).Position;
        var inHeader = point.Y < Header.ActualHeight && point.X >= Sidebar.ActualWidth;
        if (_searchGuardTimer?.IsRunning == true && inHeader)
        {
            // Second press of a double-click that began by closing the search box: a caption double-click.
            ReleaseSearchGuard();
            ToggleMaximize();
            return;
        }

        // The box moves while it expands, so a press on it is recognised by its source element first.
        if (SearchBox.IsEditing
            && !SearchBox.IsWithin(e.OriginalSource as DependencyObject)
            && !SearchBox.Contains(point))
        {
            if (inHeader)
            {
                EndSearchFromHeader(fromClient: true);
            }
            else
            {
                SearchBox.EndEditing();
            }
        }
    }

    /// <summary>
    /// Ends the search editing for a press on the header. The collapsing box returns to its resting place, which can
    /// be right under the pointer, so for one double-click interval it and the header tabs ignore presses: the second press of a
    /// double-click then maximizes or restores the window instead of reopening the search.
    /// </summary>
    private void EndSearchFromHeader(bool fromClient)
    {
        if (!SearchBox.IsEditing)
        {
            return;
        }
        _searchGuardFromClient = fromClient;
        SearchBox.EndEditing();
        SetHeaderHitTest(false);
        if (_searchGuardTimer is null)
        {
            _searchGuardTimer = DispatcherQueue.CreateTimer();
            _searchGuardTimer.IsRepeating = false;
            _searchGuardTimer.Interval = TimeSpan.FromMilliseconds(new Windows.UI.ViewManagement.UISettings().DoubleClickTime);
            _searchGuardTimer.Tick += (_, _) => ReleaseSearchGuard();
        }
        _searchGuardTimer.Start();
    }

    private void OnCaptionPressed()
    {
        // The system only sees a caption double-click when both presses hit the caption. When the first one was a
        // client press that closed the search box, the second is completed here.
        if (_searchGuardTimer?.IsRunning == true && _searchGuardFromClient)
        {
            ReleaseSearchGuard();
            ToggleMaximize();
            return;
        }
        EndSearchFromHeader(fromClient: false);
    }

    private void ReleaseSearchGuard()
    {
        _searchGuardTimer?.Stop();
        SetHeaderHitTest(true);
    }

    /// <summary>The search box and the page's header tabs, which reappear when the search closes.</summary>
    private void SetHeaderHitTest(bool enabled)
    {
        SearchBox.IsHitTestVisible = enabled;
        foreach (var element in _headerInteractive)
        {
            element.IsHitTestVisible = enabled;
        }
    }

    #endregion

    #region Window chrome

    private void OnRootSizeChanged()
    {
        // sidebar-short: tighter spacing when the window is lower than 740.
        var isShort = RootGrid.ActualHeight < SidebarShortHeight;
        BackButton.Margin = new Thickness(0, 0, 0, isShort ? 35 : 40);
        foreach (var item in new[] { NavHome, NavSelected, NavDynamic })
        {
            item.Margin = new Thickness(0, 0, 0, isShort ? 15 : 20);
        }
        foreach (var child in SidebarBottom.Children.OfType<FrameworkElement>().SkipLast(1))
        {
            child.Margin = new Thickness(0, 0, 0, isShort ? 10 : 15);
        }
        UpdateDragRegions();
    }

    private void UpdateSearchBoxPosition()
    {
        // Active search box moves to the header centre: right = calc(50% - 247px) of the header.
        var right = SearchBox.IsExpanded ? Header.ActualWidth / 2 - 247 - Header.Padding.Right : 140;
        SearchBox.Margin = new Thickness(0, 20, Math.Max(right, 140), 0);

        // The click-through rectangles are read from the layout: lay the new size and position out first, or the
        // rectangles keep the previous bounds and presses on the moved box start a window drag instead.
        Header.UpdateLayout();
        UpdateDragRegions();
    }

    private void UpdateMaximizeButton()
    {
        var maximized = AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized };
        MaximizeButton.Tag = maximized ? "WindowRestore" : "WindowMaximize";
        BiliToolTip.SetText(MaximizeButton, maximized ? "还原" : "最大化");
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e)
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.Minimize();
        }
    }

    private void OnMaximizeClick(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void ToggleMaximize()
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            if (presenter.State == OverlappedPresenterState.Maximized)
            {
                presenter.Restore();
            }
            else
            {
                presenter.Maximize();
            }
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    /// <summary>
    /// Sidebar and header are drag areas; their buttons, tabs and the search box stay clickable. Under a modal popup
    /// nothing drags.
    /// </summary>
    private void UpdateDragRegions()
    {
        if (RootGrid.XamlRoot is null)
        {
            return;
        }
        if (_modalCount > 0)
        {
            ModalLayer.BlockDragRegions(AppWindow);
            return;
        }
        var scale = RootGrid.XamlRoot.RasterizationScale;
        var source = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);

        source.SetRegionRects(NonClientRegionKind.Caption, [ToRect(Sidebar, scale), ToRect(Header, scale)]);

        var passthrough = new List<RectInt32>();
        void Add(FrameworkElement element)
        {
            if (element.Visibility == Visibility.Visible && element.ActualWidth > 0)
            {
                passthrough.Add(ToRect(element, scale));
            }
        }
        Add(BackButton);
        Add(NavHome);
        Add(NavSelected);
        Add(NavDynamic);
        Add(NavMine);
        foreach (var child in SidebarBottom.Children.OfType<FrameworkElement>())
        {
            Add(child);
        }
        foreach (var element in SearchBox.InteractiveElements)
        {
            Add(element);
        }
        Add(CaptionButtons);
        foreach (var element in _headerInteractive)
        {
            Add(element);
        }
        source.SetRegionRects(NonClientRegionKind.Passthrough, [.. passthrough]);
    }

    private static RectInt32 ToRect(FrameworkElement element, double scale)
    {
        var bounds = element.TransformToVisual(null).TransformBounds(
            new Windows.Foundation.Rect(0, 0, element.ActualWidth, element.ActualHeight));
        return new RectInt32(
            (int)Math.Round(bounds.X * scale),
            (int)Math.Round(bounds.Y * scale),
            (int)Math.Round(bounds.Width * scale),
            (int)Math.Round(bounds.Height * scale));
    }

    #endregion
}
