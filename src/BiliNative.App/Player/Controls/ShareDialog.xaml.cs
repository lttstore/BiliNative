using System.Text.RegularExpressions;
using BiliNative.App.Controls;
using BiliNative.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace BiliNative.App.Player.Controls;

/// <summary>
/// 分享至 dialog: a QR code of the video link, QQ空间 / 微博 / QQ through their web share pages in the default browser,
/// and 微信 / 复制链接, which copy 【title】link to the clipboard for pasting.
/// </summary>
public sealed partial class ShareDialog : UserControl
{
    private const string WeiboAppKey = "2841902482";
    private const int SummaryLength = 120;

    private VideoDetail? _detail;
    private string _link = string.Empty;

    public ShareDialog() => InitializeComponent();

    /// <summary>Raised when a share target ran, with the toast to show; the dialog should close.</summary>
    public event EventHandler<string?>? Completed;

    public event EventHandler? CloseRequested;

    /// <summary>Prepares the dialog for the part <paramref name="cid"/> of <paramref name="detail"/>.</summary>
    public void Show(VideoDetail detail, long cid)
    {
        _detail = detail;
        var page = detail.Parts.FirstOrDefault(p => p.Cid == cid)?.Page ?? 1;
        _link = $"https://www.bilibili.com/video/{detail.Bvid}" + (page > 1 ? $"?p={page}" : string.Empty);
        QrPath.Data = LoginDialog.BuildGeometry(QrEncoder.Encode(WithSource("weixin_pc")));
    }

    /// <summary>The link tagged with the share target, as the official client sends it.</summary>
    private string WithSource(string source)
        => _link + (_link.Contains('?') ? "&" : "?") + "share_source=" + source + "&share_medium=web";

    /// <summary>Copies 【title】link; V while the dialog is open does the same.</summary>
    public void CopyLink()
    {
        if (_detail is null)
        {
            return;
        }
        var package = new DataPackage();
        package.SetText($"【{_detail.Title}】{_link}");
        try
        {
            Clipboard.SetContent(package);
            Clipboard.Flush();
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            AppLog.Write("share", $"clipboard failed: {ex.Message}");
            Completed?.Invoke(this, "复制失败，请重试");
            return;
        }
        Completed?.Invoke(this, "已复制到剪贴板");
    }

    private void Open(string baseUrl, IEnumerable<(string Key, string Value)> query)
    {
        var url = baseUrl + string.Join('&', query.Select(p => p.Key + "=" + Uri.EscapeDataString(p.Value)));
        _ = LaunchAsync(url);
    }

    private async Task LaunchAsync(string url)
    {
        bool launched;
        try
        {
            launched = await Windows.System.Launcher.LaunchUriAsync(new Uri(url));
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UriFormatException)
        {
            AppLog.Write("share", $"launch failed: {ex.Message}");
            launched = false;
        }
        Completed?.Invoke(this, launched ? null : "无法打开浏览器，请稍后重试");
    }

    private string Description => $"{_detail!.Title} UP主：{_detail.Owner.Name}";

    private string Summary
    {
        get
        {
            var text = _detail!.Description;
            text = text.Length > SummaryLength ? text[..SummaryLength] : text;
            return Regex.Replace(text, "https?://", string.Empty, RegexOptions.IgnoreCase);
        }
    }

    private void OnQzoneClick(object sender, RoutedEventArgs e)
    {
        if (_detail is null)
        {
            return;
        }
        Open("https://sns.qzone.qq.com/cgi-bin/qzshare/cgi_qzshare_onekey?",
        [
            ("url", WithSource("qzone_pc")),
            ("showcount", "1"),
            ("desc", Description),
            ("summary", Summary),
            ("title", _detail.Title),
            ("site", "哔哩哔哩"),
            ("pics", _detail.Cover ?? string.Empty),
            ("style", "203"),
            ("width", "98"),
            ("height", "22"),
        ]);
    }

    private void OnWeiboClick(object sender, RoutedEventArgs e)
    {
        if (_detail is null)
        {
            return;
        }
        Open("https://service.weibo.com/share/share.php?",
        [
            ("url", WithSource("weibo_pc")),
            ("type", "3"),
            ("count", "1"),
            ("appkey", WeiboAppKey),
            ("title", _detail.Title),
            ("pic", _detail.Cover ?? string.Empty),
            ("searchPic", "false"),
            ("ralateUid", string.Empty),
            ("language", "zh_cn"),
            ("rnd", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture)),
        ]);
    }

    private void OnQqClick(object sender, RoutedEventArgs e)
    {
        if (_detail is null)
        {
            return;
        }
        Open("https://connect.qq.com/widget/shareqq/index.html?",
        [
            ("url", WithSource("qq")),
            ("desc", Description),
            ("title", _detail.Title),
            ("summary", Summary),
            ("pics", _detail.Cover ?? string.Empty),
            ("flash", string.Empty),
            ("site", string.Empty),
            ("style", "201"),
            ("width", "32"),
            ("height", "32"),
        ]);
    }

    private void OnCopyClick(object sender, RoutedEventArgs e) => CopyLink();

    private void OnCloseClick(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);
}
