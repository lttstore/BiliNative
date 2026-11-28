using BiliNative.Network.Text;

namespace BiliNative.Cdn.Smoke;

/// <summary>Link recognition in description text (<see cref="TextLinks"/>).</summary>
internal static partial class OfflineChecks
{
    private static void TextLinkRules()
    {
        // Each link prints as "written => opened".
        Links("scheme links", "官网 https://www.bilibili.com/video/BV1xx411c7mD?p=2&t=10#reply 和 http://example.org",
            "https://www.bilibili.com/video/BV1xx411c7mD?p=2&t=10#reply",
            "http://example.org");
        Links("scheme in any letter case", "HTTPS://Example.COM/Path", "HTTPS://Example.COM/Path");
        Links("Chinese text right after a link", "见https://b23.tv/abc123点击查看", "https://b23.tv/abc123");
        Links("full-width punctuation ends a link", "链接：https://a.com/x，另一个（https://b.com/y）。完",
            "https://a.com/x", "https://b.com/y");
        Links("sentence punctuation is left out", "Go to https://a.com/x. Or https://a.com/y!? Or https://a.com/z...",
            "https://a.com/x", "https://a.com/y", "https://a.com/z");
        Links("an unbalanced closing bracket is left out", "(see https://a.com/x) [https://a.com/y]",
            "https://a.com/x", "https://a.com/y");
        Links("balanced brackets stay in the link", "https://en.wikipedia.org/wiki/Foo_(bar) end",
            "https://en.wikipedia.org/wiki/Foo_(bar)");
        Links("quotes and angle brackets end a link", "\"https://a.com/q\" <https://a.com/r>", "https://a.com/q", "https://a.com/r");
        Links("links separated by a comma", "https://a.com/1,https://b.com/2;https://c.com/3",
            "https://a.com/1", "https://b.com/2", "https://c.com/3");
        Links("a link inside a query stays one link", "https://a.com/go?url=https://b.com/x", "https://a.com/go?url=https://b.com/x");
        Links("links at the start and end, across lines", "https://a.com/1\n第二行 www.example.com\nb23.tv/xyz",
            "https://a.com/1", "www.example.com => https://www.example.com", "b23.tv/xyz => https://b23.tv/xyz");
        Links("port, user info, IPv4 and localhost", "http://user@a.com:8080/x http://192.168.1.1/admin http://localhost:3000/",
            "http://user@a.com:8080/x", "http://192.168.1.1/admin", "http://localhost:3000/");
        Links("bilibili hosts without a scheme need a path",
            "space.bilibili.com/123 和 bilibili.com/video/BV1 和 m.bilibili.com/ 但 bilibili.com 与 b23.tv 不是",
            "space.bilibili.com/123 => https://space.bilibili.com/123",
            "bilibili.com/video/BV1 => https://bilibili.com/video/BV1",
            "m.bilibili.com/ => https://m.bilibili.com/");
        Links("www links need a domain after www", "www.bilibili.com/read/cv1 www.a www. wwwexample.com",
            "www.bilibili.com/read/cv1 => https://www.bilibili.com/read/cv1");
        Links("other bare domains stay text", "github.com/user/repo example.com notbilibili.com/x bilibili.com.evil.cn/x");
        Links("e-mail addresses stay text", "邮箱 me@bilibili.com/x 或 up@www.example.com");
        Links("version numbers, times and ids stay text", "v1.2.3 版本 3.14 12:30 BV1xx411c7mD av170001 2024.01.01");
        Links("a link must start at a word boundary", "xhttps://a.com/x a.www.b.com 1b23.tv/x _www.a.com");
        Links("a scheme without a host is not a link", "http:// https://. https://中文.com https://a https://-a.com/ ftp://a.com javascript:alert(1)");
        Links("non-ASCII ends the path", "https://search.bilibili.com/all?keyword=原神", "https://search.bilibili.com/all?keyword=");

        var text = "前言 https://a.com/x，后记";
        var segments = TextLinks.Split(text);
        Check(string.Concat(segments.Select(s => s.Text)) == text, "the segments join back into the text");
        Check(segments.Count == 3 && !segments[0].IsLink && segments[1].IsLink && !segments[2].IsLink
              && segments[1].Text == "https://a.com/x" && segments[2].Text == "，后记",
            $"text, link, text: {string.Join(" | ", segments.Select(s => (s.IsLink ? "link " : "text ") + s.Text))}");
        Check(TextLinks.Split(string.Empty).Count == 0 && TextLinks.Split(null).Count == 0, "empty text has no segments");
        Check(TextLinks.Split("纯文本").Single() is { IsLink: false, Text: "纯文本" }, "text without links is one plain segment");
        Check(TextLinks.Find("www.a.com").Single().Url.Scheme == Uri.UriSchemeHttps
              && TextLinks.Find("http://a.com").Single().Url.Scheme == Uri.UriSchemeHttp,
            "an address without a scheme opens over https; a written scheme is kept");
    }

    private static void Links(string name, string text, params string[] expected)
    {
        var found = TextLinks.Find(text).Select(link =>
        {
            var written = text.Substring(link.Start, link.Length);
            return written == link.Url.OriginalString ? written : $"{written} => {link.Url.OriginalString}";
        }).ToList();
        Check(found.SequenceEqual(expected), $"{name}: [{string.Join(", ", found)}]");
    }
}
