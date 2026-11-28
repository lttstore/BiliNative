using BiliNative.App.Player;
using BiliNative.Network.Media;
using BiliNative.Network.Models;
using Microsoft.UI.Xaml;
using CommentPicture = BiliNative.App.Services.CommentPicture;

namespace BiliNative.App.Controls.Dynamic;

/// <summary>
/// What the parts of a dynamic card open. Videos play in the player window, pictures in the preview and users in
/// their space page; live rooms, episodes, articles and other links have no page in the app and open on the website,
/// like the home cards.
/// </summary>
internal static class DynamicActions
{
    private const int PreviewThumbnailSize = 480;

    public static void OpenVideo(string bvid, string? title = null, string? cover = null)
        => PlayerWindowManager.Open(new PlayerLaunchRequest(bvid, 0, title, cover));

    public static void OpenSpace(long mid) => Navigation.SpaceNavigation.Open(mid);

    public static async void OpenWeb(string? url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            await Windows.System.Launcher.LaunchUriAsync(uri);
        }
    }

    /// <summary>Opens the preview on <paramref name="index"/>; a small uncropped copy shows until the original loads.</summary>
    public static void ShowPictures(FrameworkElement anchor, IReadOnlyList<DynamicPicture> pictures, int index)
    {
        var list = pictures.Select(picture => new CommentPicture(PreviewThumbnail(picture), picture.Url, picture.Width, picture.Height)).ToList();
        PicturePreview.Show(anchor, list, index);
    }

    /// <summary>A copy of <paramref name="url"/> at <paramref name="width"/> × <paramref name="height"/> pixels, cropped to fill.</summary>
    public static string Thumbnail(string url, double width, double height)
        => BiliImageUrl.Resize(url, Math.Max(1, (int)Math.Ceiling(width)), Math.Max(1, (int)Math.Ceiling(height)), BiliImageFormat.WebP);

    private static string PreviewThumbnail(DynamicPicture picture)
    {
        var shorter = Math.Min(picture.Width, picture.Height);
        if (shorter <= 0)
        {
            return picture.Url;
        }
        var scale = Math.Min(1d, (double)PreviewThumbnailSize / shorter);
        return BiliImageUrl.Resize(
            picture.Url,
            Math.Max(1, (int)(picture.Width * scale)),
            Math.Max(1, (int)(picture.Height * scale)),
            BiliImageFormat.WebP,
            crop: false);
    }
}
