using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace BiliNative.App.Player;

/// <summary>x:Bind helpers for the player panel templates.</summary>
public static class PlayerImages
{
    /// <summary>Remote image decoded at <paramref name="width"/> logical pixels, or null without a URL.</summary>
    public static ImageSource? Cover(string? url, int width)
    {
        if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url.StartsWith("//", StringComparison.Ordinal) ? "https:" + url : url, UriKind.Absolute, out var uri))
        {
            return null;
        }
        return new BitmapImage
        {
            DecodePixelType = DecodePixelType.Logical,
            DecodePixelWidth = width,
            UriSource = uri,
        };
    }
}
