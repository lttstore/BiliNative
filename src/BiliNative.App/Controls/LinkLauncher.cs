using System.Runtime.InteropServices;
using BiliNative.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BiliNative.App.Controls;

internal enum LinkOpenResult
{
    Opened,
    Cancelled,
    Failed,
}

/// <summary>
/// Opens web links written in user content in the default browser. Unless the user chose to always open them
/// (<see cref="AppSettings.ConfirmExternalLinks"/>), a dialog shows the full address first. Only http and https
/// addresses are opened.
/// </summary>
internal static class LinkLauncher
{
    private const double DialogWidth = 400;
    private const double AddressMaxHeight = 120;

    /// <param name="anchor">Element whose window shows the dialog.</param>
    public static async Task<LinkOpenResult> OpenAsync(FrameworkElement anchor, Uri url)
    {
        if (!url.IsAbsoluteUri || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps))
        {
            return LinkOpenResult.Cancelled;
        }
        var settings = AppSettings.Current;
        if (settings.ConfirmExternalLinks)
        {
            var (confirmed, always) = await ConfirmAsync(anchor, url);
            if (!confirmed)
            {
                return LinkOpenResult.Cancelled;
            }
            if (always)
            {
                settings.ConfirmExternalLinks = false;
                settings.Save();
            }
        }
        try
        {
            return await Windows.System.Launcher.LaunchUriAsync(url) ? LinkOpenResult.Opened : LinkOpenResult.Failed;
        }
        catch (Exception ex) when (ex is COMException or UriFormatException)
        {
            AppLog.Write("link", $"launch failed: {ex.Message}");
            return LinkOpenResult.Failed;
        }
    }

    /// <summary>「是否前往该链接？」 with the address and 「以后一律跳转」.</summary>
    private static async Task<(bool Confirmed, bool Always)> ConfirmAsync(FrameworkElement anchor, Uri url)
    {
        var dialog = new BiliDialog
        {
            Title = "是否前往该链接？",
            DialogWidth = DialogWidth,
            ConfirmText = "前往",
            ConfirmKind = DialogConfirmKind.Pink,
        };
        var always = new CheckBox
        {
            Content = "以后一律跳转",
            Margin = new Thickness(0, 16, 0, 0),
            Style = (Style)dialog.Resources["BiliCheckBoxStyle"],
        };
        dialog.Body = new StackPanel
        {
            Children =
            {
                new Border
                {
                    Padding = new Thickness(12, 8, 12, 8),
                    Background = ThemeBrushes.Get(anchor, "GraphBgThinBrush"),
                    CornerRadius = new CornerRadius(6),
                    Child = new ScrollViewer
                    {
                        MaxHeight = AddressMaxHeight,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        Content = new TextBlock
                        {
                            Text = url.OriginalString,
                            FontSize = 13,
                            LineHeight = 20,
                            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                            IsTextSelectionEnabled = true,
                            TextWrapping = TextWrapping.Wrap,
                        },
                    },
                },
                always,
            },
        };
        var confirmed = await dialog.ShowAsync(anchor);
        return (confirmed, confirmed && always.IsChecked == true);
    }
}
