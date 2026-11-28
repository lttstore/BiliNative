using System.Net;
using BiliNative.Network.Internal;
using BiliNative.Network.Models;

namespace BiliNative.Network.Media;

/// <summary>Kind of host serving a media URL.</summary>
public enum StreamHostKind
{
    /// <summary>bilibili's own UPOS origin/mirror CDN (<c>upos-*.bilivideo.com</c> and similar).</summary>
    Upos,

    /// <summary>Edge MCDN nodes (<c>*.mcdn.bilivideo.cn</c>, <c>os=mcdn</c>).</summary>
    Mcdn,

    /// <summary>P2P / PCDN nodes: explicit port, raw IP, or <c>*.szbdyd.com</c>.</summary>
    Pcdn,

    /// <summary>Third-party CDN such as Akamai (<c>*.akamaized.net</c>).</summary>
    ThirdParty,

    Unknown,
}

/// <summary>Reason a media URL cannot be served from another mirror by swapping its host.</summary>
public enum StreamSwitchExclusion
{
    None,

    /// <summary>Not http/https.</summary>
    UnsupportedScheme,

    /// <summary>Explicit port (PCDN / P2P nodes such as <c>:4483</c>, <c>:8082</c>).</summary>
    ExplicitPort,

    /// <summary>MCDN edge node (<c>*.mcdn.*</c> host or <c>os=mcdn</c>).</summary>
    Mcdn,

    /// <summary>Path is not a media file (<c>.m4s</c>/<c>.mp4</c>/<c>.flv</c> or <c>/upgcxcode/</c>).</summary>
    NotMedia,

    /// <summary>Host is outside <c>*.bilivideo.com</c> (for example Akamai).</summary>
    NotBilivideo,

    /// <summary>A <c>302</c> redirector host.</summary>
    Redirector302,

    /// <summary><c>upos-sz-mirror14b.bilivideo.com</c>, excluded by the CDN switcher's candidate rule.</summary>
    Mirror14b,
}

/// <summary>A distinct host found in a play URL response.</summary>
/// <param name="Host">Lowercase host name.</param>
/// <param name="Port">Explicit port, or null for the scheme default.</param>
/// <param name="IsSwitchCandidate">
/// True when the URL may be served from another UPOS mirror by swapping the host: https/http on
/// <c>*.bilivideo.com</c>, no explicit port, not MCDN, not a <c>302</c> redirector and not <c>upos-sz-mirror14b</c>.
/// </param>
/// <param name="UrlCount">How many stream URLs use this host.</param>
/// <param name="IsPrimary">True when at least one stream uses this host as its base URL.</param>
public sealed record StreamHost(string Host, int? Port, StreamHostKind Kind, bool IsSwitchCandidate, int UrlCount, bool IsPrimary);

/// <summary>Extracts candidate CDN hosts from stream URLs (groundwork for CDN selection).</summary>
public static class StreamHostExtractor
{
    private const string BilivideoSuffix = ".bilivideo.com";

    /// <summary>All distinct hosts in the response, in first-seen order (base URLs before backups).</summary>
    public static IReadOnlyList<StreamHost> ExtractHosts(PlayUrlInfo playUrl)
    {
        ArgumentNullException.ThrowIfNull(playUrl);
        var streams = playUrl.Videos.Concat(playUrl.Audios).Concat(playUrl.DolbyAudios);
        if (playUrl.FlacAudio is not null)
        {
            streams = streams.Append(playUrl.FlacAudio);
        }

        var primary = streams.Select(s => s.BaseUrl)
            .Concat(playUrl.ProgressiveSegments.Select(s => s.Url));
        var backups = streams.SelectMany(s => s.BackupUrls)
            .Concat(playUrl.ProgressiveSegments.SelectMany(s => s.BackupUrls));
        return Extract(primary, backups);
    }

    /// <summary>All distinct hosts in an arbitrary URL list, in first-seen order.</summary>
    public static IReadOnlyList<StreamHost> ExtractHosts(IEnumerable<string> urls) => Extract(urls, []);

    /// <summary>Classifies a single media URL.</summary>
    public static StreamHostKind Classify(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        var host = url.IdnHost.ToLowerInvariant();
        if (IsMcdn(url, host))
        {
            return StreamHostKind.Mcdn;
        }

        if (!url.IsDefaultPort || IPAddress.TryParse(host, out _) || host.EndsWith(".szbdyd.com", StringComparison.Ordinal))
        {
            return StreamHostKind.Pcdn;
        }

        if (host.EndsWith(BilivideoSuffix, StringComparison.Ordinal) || host.EndsWith(".bilivideo.cn", StringComparison.Ordinal))
        {
            return StreamHostKind.Upos;
        }

        return host.EndsWith(".akamaized.net", StringComparison.Ordinal) ? StreamHostKind.ThirdParty : StreamHostKind.Unknown;
    }

    /// <summary>Mirror of the CDN switcher's candidate rule for host replacement.</summary>
    public static bool IsSwitchCandidate(Uri url) => GetSwitchExclusion(url) == StreamSwitchExclusion.None;

    /// <summary>Why a media URL is not a host-replacement candidate; <see cref="StreamSwitchExclusion.None"/> when it is.</summary>
    public static StreamSwitchExclusion GetSwitchExclusion(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        var host = url.IdnHost.ToLowerInvariant();
        if (url.Scheme is not ("https" or "http"))
        {
            return StreamSwitchExclusion.UnsupportedScheme;
        }

        if (!url.IsDefaultPort)
        {
            return StreamSwitchExclusion.ExplicitPort;
        }

        if (IsMcdn(url, host))
        {
            return StreamSwitchExclusion.Mcdn;
        }

        var path = url.AbsolutePath;
        var isMedia = path.Contains("/upgcxcode/", StringComparison.Ordinal) ||
                      path.EndsWith(".m4s", StringComparison.OrdinalIgnoreCase) ||
                      path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) ||
                      path.EndsWith(".flv", StringComparison.OrdinalIgnoreCase);
        return isMedia ? GetHostExclusion(host) : StreamSwitchExclusion.NotMedia;
    }

    /// <summary>Host-only part of <see cref="GetSwitchExclusion"/>, for hosts known without a URL (user-defined, learned).</summary>
    public static StreamSwitchExclusion GetHostExclusion(string host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (host.Contains(".mcdn.", StringComparison.Ordinal))
        {
            return StreamSwitchExclusion.Mcdn;
        }

        if (!host.EndsWith(BilivideoSuffix, StringComparison.Ordinal))
        {
            return StreamSwitchExclusion.NotBilivideo;
        }

        if (host.Split('.')[0].Contains("302", StringComparison.Ordinal))
        {
            return StreamSwitchExclusion.Redirector302;
        }

        return host == "upos-sz-mirror14b.bilivideo.com" ? StreamSwitchExclusion.Mirror14b : StreamSwitchExclusion.None;
    }

    private static IReadOnlyList<StreamHost> Extract(IEnumerable<string> primaryUrls, IEnumerable<string> backupUrls)
    {
        var order = new List<string>();
        var entries = new Dictionary<string, (int? Port, StreamHostKind Kind, bool Candidate, int Count, bool Primary)>(StringComparer.Ordinal);

        void Visit(string? raw, bool isPrimary)
        {
            if (string.IsNullOrWhiteSpace(raw) || !Uri.TryCreate(raw, UriKind.Absolute, out var url))
            {
                return;
            }

            var host = url.IdnHost.ToLowerInvariant();
            var key = url.IsDefaultPort ? host : $"{host}:{url.Port}";
            if (entries.TryGetValue(key, out var entry))
            {
                entries[key] = entry with { Count = entry.Count + 1, Primary = entry.Primary || isPrimary, Candidate = entry.Candidate || IsSwitchCandidate(url) };
                return;
            }

            order.Add(key);
            entries[key] = (url.IsDefaultPort ? null : url.Port, Classify(url), IsSwitchCandidate(url), 1, isPrimary);
        }

        foreach (var url in primaryUrls)
        {
            Visit(url, isPrimary: true);
        }

        foreach (var url in backupUrls)
        {
            Visit(url, isPrimary: false);
        }

        return order.Select(key =>
        {
            var e = entries[key];
            var host = e.Port is null ? key : key[..key.LastIndexOf(':')];
            return new StreamHost(host, e.Port, e.Kind, e.Candidate, e.Count, e.Primary);
        }).ToList();
    }

    private static bool IsMcdn(Uri url, string host) =>
        host.Contains(".mcdn.", StringComparison.Ordinal) ||
        string.Equals(UrlQuery.GetValue(url, "os"), "mcdn", StringComparison.Ordinal);
}
