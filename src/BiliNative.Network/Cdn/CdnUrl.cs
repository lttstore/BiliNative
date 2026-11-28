using BiliNative.Network.Media;
using BiliNative.Network.Models;

namespace BiliNative.Network.Cdn;

/// <summary>Host validation and host-only URL rewriting for stream URLs.</summary>
public static class CdnUrl
{
    private const string BilivideoSuffix = ".bilivideo.com";

    /// <summary>
    /// Lowercases and trims a bare host name. Returns null for anything that is not a plain DNS name
    /// (scheme, port, path, user info or invalid characters).
    /// </summary>
    public static string? NormalizeHost(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var host = value.Trim().ToLowerInvariant();
        if (host.EndsWith('.'))
        {
            host = host[..^1];
        }

        if (host.Length is 0 or > 253 || host.Contains("..", StringComparison.Ordinal) || host[0] is '.' or '-')
        {
            return null;
        }

        foreach (var c in host)
        {
            if (c is not ((>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '-'))
            {
                return null;
            }
        }

        return host;
    }

    /// <summary>
    /// True when a stream URL may be redirected to <paramref name="host"/> by swapping the host: a
    /// <c>*.bilivideo.com</c> mirror that is not an MCDN node, a <c>302</c> redirector or <c>upos-sz-mirror14b</c>.
    /// </summary>
    public static bool IsRewriteTarget(string? host) =>
        NormalizeHost(host) is { } normalized &&
        normalized.EndsWith(BilivideoSuffix, StringComparison.Ordinal) &&
        StreamHostExtractor.GetHostExclusion(normalized) == StreamSwitchExclusion.None;

    /// <summary>
    /// Replaces scheme and host of a switchable stream URL (see <see cref="StreamHostExtractor.IsSwitchCandidate"/>)
    /// with <c>https://</c><paramref name="host"/>. Path and the signed query string are kept byte for byte.
    /// Returns false when the source is not switchable (explicit port, MCDN, non-bilivideo, ...) or the target is
    /// not a rewrite target.
    /// </summary>
    public static bool TryReplaceHost(string url, string host, out string rewritten)
    {
        rewritten = string.Empty;
        if (string.IsNullOrEmpty(url) ||
            !IsRewriteTarget(host) ||
            !Uri.TryCreate(url, UriKind.Absolute, out var source) ||
            !StreamHostExtractor.IsSwitchCandidate(source) ||
            !string.IsNullOrEmpty(source.UserInfo))
        {
            return false;
        }

        var authorityStart = url.IndexOf("://", StringComparison.Ordinal);
        if (authorityStart < 0)
        {
            return false;
        }

        authorityStart += 3;
        var tailStart = url.IndexOfAny(['/', '?', '#'], authorityStart);
        var tail = tailStart < 0 ? "/" : url[tailStart..];
        rewritten = "https://" + NormalizeHost(host) + tail;
        return true;
    }

    /// <inheritdoc cref="TryReplaceHost"/>
    /// <exception cref="ArgumentException">The source URL is not switchable or the host is not a rewrite target.</exception>
    public static string ReplaceHost(string url, string host) =>
        TryReplaceHost(url, host, out var rewritten)
            ? rewritten
            : throw new ArgumentException($"Cannot route this stream URL to '{host}'.", nameof(url));

    /// <summary>
    /// URL of <paramref name="stream"/> served by <paramref name="host"/>: the URL playurl issued on that host if
    /// there is one, otherwise the first switchable URL with its host swapped. Null when neither is possible.
    /// </summary>
    public static string? ResolveForHost(DashStream stream, string host)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var normalized = NormalizeHost(host);
        if (normalized is null)
        {
            return null;
        }

        foreach (var raw in stream.AllUrls)
        {
            if (Uri.TryCreate(raw, UriKind.Absolute, out var url) &&
                url.IdnHost.Equals(normalized, StringComparison.OrdinalIgnoreCase) &&
                IsDirectlyUsable(url))
            {
                return raw;
            }
        }

        if (!IsRewriteTarget(normalized))
        {
            return null;
        }

        foreach (var raw in stream.AllUrls)
        {
            if (TryReplaceHost(raw, normalized, out var rewritten))
            {
                return rewritten;
            }
        }

        return null;
    }

    /// <summary>Host of an absolute URL in lowercase, or null.</summary>
    public static string? HostOf(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var parsed) ? parsed.IdnHost.ToLowerInvariant() : null;

    /// <summary>
    /// True for an issued URL that may be used as is: switchable, or a non-bilivideo UPOS/third-party host
    /// without port or MCDN markers.
    /// </summary>
    internal static bool IsDirectlyUsable(Uri url) => StreamHostExtractor.GetSwitchExclusion(url) switch
    {
        StreamSwitchExclusion.None => true,
        StreamSwitchExclusion.NotBilivideo => StreamHostExtractor.Classify(url) is StreamHostKind.ThirdParty or StreamHostKind.Upos,
        _ => false,
    };

    /// <summary>Probe range <c>bytes=offset-(offset+length-1)</c>.</summary>
    internal static ByteRange ProbeRange(long offset, int length) => new(offset, offset + Math.Max(length, 1) - 1);
}
