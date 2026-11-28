using System.Globalization;
using System.Text;

namespace BiliNative.Network.Media;

/// <summary>Output format of the BFS image processor.</summary>
public enum BiliImageFormat
{
    /// <summary>Keep the original format (no extension suffix).</summary>
    Original,
    WebP,
    Avif,
    Jpeg,
    Png,
}

/// <summary>
/// Helpers for bilibili BFS image URLs (<c>*.hdslb.com/bfs/...</c>, <c>*.biliimg.com/bfs/...</c>). The processor syntax is
/// <c>{url}@{w}w_{h}h_{c}c_{q}q.{format}</c>: parameters joined by <c>_</c>, the format always last after a dot.
/// </summary>
public static class BiliImageUrl
{
    /// <summary>Upgrades <c>http://</c> and protocol-relative URLs to https; returns other values unchanged.</summary>
    public static string Normalize(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return string.Empty;
        }

        if (url.StartsWith("//", StringComparison.Ordinal))
        {
            return "https:" + url;
        }

        return url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? "https://" + url[7..] : url;
    }

    /// <summary>True for URLs the BFS processor can resize.</summary>
    public static bool IsResizable(string? url)
    {
        if (!Uri.TryCreate(Normalize(url), UriKind.Absolute, out var uri))
        {
            return false;
        }

        var host = uri.Host;
        var bfsHost = host.EndsWith(".hdslb.com", StringComparison.OrdinalIgnoreCase) ||
                      host.EndsWith(".biliimg.com", StringComparison.OrdinalIgnoreCase);
        return bfsHost && uri.AbsolutePath.StartsWith("/bfs/", StringComparison.Ordinal);
    }

    /// <summary>
    /// Requests a resized copy, e.g. <c>cover.jpg@672w_378h_1c.webp</c>. Pass physical pixels (display size × scale
    /// factor). Non-BFS URLs are returned normalized but otherwise unchanged; an existing processor suffix is replaced.
    /// </summary>
    /// <param name="width">Target width in pixels; 0 to leave unconstrained.</param>
    /// <param name="height">Target height in pixels; 0 to leave unconstrained.</param>
    /// <param name="crop">Crop to exactly width × height (<c>1c</c>) instead of fitting inside.</param>
    /// <param name="quality">Encoder quality 1-100 for WebP/AVIF/JPEG; null for the server default.</param>
    public static string Resize(string? url, int width, int height, BiliImageFormat format = BiliImageFormat.WebP, bool crop = true, int? quality = null)
    {
        var normalized = Normalize(url);
        if (!IsResizable(normalized))
        {
            return normalized;
        }

        var baseUrl = StripProcessing(normalized);
        var builder = new StringBuilder(baseUrl.Length + 32).Append(baseUrl).Append('@');
        var hasParameter = false;

        void Append(string part)
        {
            if (hasParameter)
            {
                builder.Append('_');
            }

            builder.Append(part);
            hasParameter = true;
        }

        if (width > 0)
        {
            Append(width.ToString(CultureInfo.InvariantCulture) + "w");
        }

        if (height > 0)
        {
            Append(height.ToString(CultureInfo.InvariantCulture) + "h");
        }

        if (crop && width > 0 && height > 0)
        {
            Append("1c");
        }

        if (quality is > 0 and <= 100 && format is BiliImageFormat.WebP or BiliImageFormat.Avif or BiliImageFormat.Jpeg)
        {
            Append(quality.Value.ToString(CultureInfo.InvariantCulture) + "q");
        }

        builder.Append(format switch
        {
            BiliImageFormat.WebP => ".webp",
            BiliImageFormat.Avif => ".avif",
            BiliImageFormat.Jpeg => ".jpg",
            BiliImageFormat.Png => ".png",
            _ => string.Empty,
        });
        return builder.ToString();
    }

    /// <summary>Removes an existing <c>@...</c> processor suffix (and any query string).</summary>
    public static string StripProcessing(string url)
    {
        var query = url.IndexOfAny(['?', '#']);
        if (query >= 0)
        {
            url = url[..query];
        }

        var lastSlash = url.LastIndexOf('/');
        var at = url.IndexOf('@', lastSlash + 1);
        return at >= 0 ? url[..at] : url;
    }
}
