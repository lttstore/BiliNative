using BiliNative.App.Services;
using BiliNative.Network;
using BiliNative.Network.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;

namespace BiliNative.App.Controls;

/// <summary>
/// Modal QR-code login: shows a code for the bilibili mobile app and polls until it is confirmed there, or in the
/// default browser, which can open the code's confirm page. Passwords and SMS codes never pass through this app.
/// </summary>
public sealed partial class LoginDialog : UserControl
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(1500);

    private readonly CancellationTokenSource _cts = new();
    private TaskCompletionSource<bool>? _result;
    private Popup? _popup;
    private XamlRoot? _root;
    private string? _confirmUrl;

    public LoginDialog()
    {
        InitializeComponent();
    }

    /// <summary>Shows the dialog over the window of <paramref name="anchor"/>; true once the login is confirmed.</summary>
    public Task<bool> ShowAsync(FrameworkElement anchor)
    {
        _result = new TaskCompletionSource<bool>();
        _root = anchor.XamlRoot;
        RequestedTheme = anchor.ActualTheme;
        Width = _root.Size.Width;
        Height = _root.Size.Height;

        _popup = new Popup { XamlRoot = _root, Child = this };
        _root.Changed += OnRootChanged;
        _popup.IsOpen = true;
        ModalLayer.NotifyOpened(_root);
        Focus(FocusState.Programmatic);
        _ = RunAsync();
        return _result.Task;
    }

    /// <summary>One login attempt: a fresh code, polled until it is confirmed, expires or fails.</summary>
    private async Task RunAsync()
    {
        var token = _cts.Token;
        QrPath.Data = null;
        Cover.Visibility = Visibility.Collapsed;
        LoadingRing.IsActive = true;
        SetConfirmUrl(null);
        try
        {
            var code = await App.Bili.Account.CreateLoginQrCodeAsync(token);
            QrPath.Data = BuildGeometry(QrEncoder.Encode(code.Url));
            LoadingRing.IsActive = false;
            SetConfirmUrl(code.Url);

            while (true)
            {
                await Task.Delay(PollInterval, token);
                switch (await App.Bili.Account.PollLoginQrCodeAsync(code.Key, token))
                {
                    case LoginQrState.Confirmed:
                        AppLog.Write("account", "login confirmed");
                        Complete(true);
                        return;
                    case LoginQrState.WaitingForConfirm:
                        ShowCover("扫码成功\n请确认登录", canRefresh: false);
                        break;
                    case LoginQrState.Expired:
                        SetConfirmUrl(null);
                        ShowCover("二维码已过期", canRefresh: true);
                        return;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is BiliApiException or HttpRequestException or ArgumentException)
        {
            AppLog.Write("account", $"login failed: {ex.Message}");
            LoadingRing.IsActive = false;
            ShowCover("二维码加载失败", canRefresh: true);
        }
    }

    /// <summary>
    /// The confirm page of the current code; null while no valid code is shown. Opening it in the browser lets the
    /// user log in there (SMS or password) and confirm, which completes this dialog through the same polling.
    /// </summary>
    private void SetConfirmUrl(string? url)
    {
        _confirmUrl = url;
        BrowserLoginButton.IsEnabled = url is not null;
    }

    private async void OnBrowserLoginClick(object sender, RoutedEventArgs e)
    {
        if (_confirmUrl is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            await Launcher.LaunchUriAsync(uri);
        }
    }

    private void ShowCover(string text, bool canRefresh)
    {
        CoverText.Text = text;
        RefreshButton.Visibility = canRefresh ? Visibility.Visible : Visibility.Collapsed;
        Cover.Visibility = Visibility.Visible;
    }

    /// <summary>One rectangle per horizontal run of dark modules, in module units.</summary>
    internal static GeometryGroup BuildGeometry(bool[,] modules)
    {
        var size = modules.GetLength(0);
        var group = new GeometryGroup { FillRule = FillRule.Nonzero };
        for (var row = 0; row < size; row++)
        {
            var start = -1;
            for (var column = 0; column <= size; column++)
            {
                var dark = column < size && modules[row, column];
                if (dark && start < 0)
                {
                    start = column;
                }
                else if (!dark && start >= 0)
                {
                    group.Children.Add(new RectangleGeometry { Rect = new Rect(start, row, column - start, 1) });
                    start = -1;
                }
            }
        }
        return group;
    }

    private void Complete(bool loggedIn)
    {
        if (_popup is null)
        {
            return;
        }
        _cts.Cancel();
        _popup.IsOpen = false;
        _popup.Child = null;
        _popup = null;
        if (_root is not null)
        {
            _root.Changed -= OnRootChanged;
            ModalLayer.NotifyClosed(_root);
        }
        _result?.TrySetResult(loggedIn);
    }

    private void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        Width = sender.Size.Width;
        Height = sender.Size.Height;
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = RunAsync();

    private void OnCloseClick(object sender, RoutedEventArgs e) => Complete(false);

    private void OnMaskPressed(object sender, PointerRoutedEventArgs e) => Complete(false);

    private void OnCardPressed(object sender, PointerRoutedEventArgs e) => e.Handled = true;

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            Complete(false);
        }
    }
}
