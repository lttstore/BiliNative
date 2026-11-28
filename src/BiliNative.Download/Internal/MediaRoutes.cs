using System.Text.RegularExpressions;
using BiliNative.Network.Cdn;
using BiliNative.Network.Models;

namespace BiliNative.Download.Internal;

/// <summary>
/// URLs of one resolved play URL response for the streams of a job, with node fallback: the CDN session's route
/// first, then its fallback hosts (<see cref="CdnPlaybackSession.NextHost"/>), then the issued base and backup URLs.
/// Thread-safe; workers that fail on an outdated URL do not advance the rotation twice.
/// </summary>
internal sealed partial class MediaRoutes : IDisposable
{
    private readonly object _gate = new();
    private readonly CdnPlaybackSession? _session;
    private readonly SelectedStream _primary;
    private readonly SelectedStream? _secondary;
    private readonly List<string> _primaryIssued;
    private readonly List<string> _secondaryIssued;
    private bool _sessionExhausted;
    private int _issuedIndex;
    private int _version;
    private string _primaryUrl;
    private string? _secondaryUrl;

    public MediaRoutes(PlayUrlInfo playUrl, SelectedStream primary, SelectedStream? secondary, CdnPlaybackSession? session)
    {
        PlayUrl = playUrl;
        _primary = primary;
        _secondary = secondary;
        _session = session;
        _primaryIssued = primary.Source.AllUrls.ToList();
        _secondaryIssued = secondary?.Source.AllUrls.ToList() ?? [];
        if (session is not null)
        {
            var route = session.Current;
            _primaryUrl = route.VideoUrl;
            _secondaryUrl = secondary is null ? null : route.AudioUrl ?? secondary.Source.BaseUrl;
        }
        else
        {
            _sessionExhausted = true;
            _primaryUrl = _primaryIssued[0];
            _secondaryUrl = _secondaryIssued.FirstOrDefault();
        }
    }

    public PlayUrlInfo PlayUrl { get; }

    public SelectedStream Primary => _primary;

    public SelectedStream? Secondary => _secondary;

    /// <summary>Every node and issued URL has failed at least once since this response was resolved.</summary>
    public bool Exhausted { get; private set; }

    /// <summary>Test hook: URLs are returned with a broken signature, as if they had expired.</summary>
    public bool Mangled { get; set; }

    public string Host
    {
        get
        {
            lock (_gate)
            {
                return HostOf(_primaryUrl);
            }
        }
    }

    public (string Url, int Version) Get(StreamRole role)
    {
        lock (_gate)
        {
            var url = role == _primary.Role ? _primaryUrl : _secondaryUrl ?? throw new InvalidOperationException($"No {role} stream.");
            return (Mangled ? Mangle(url) : url, _version);
        }
    }

    /// <summary>
    /// Moves to the next node after a failure seen on <paramref name="version"/>. Returns false once every route
    /// has been tried; the last one stays current.
    /// </summary>
    public bool Rotate(int version)
    {
        lock (_gate)
        {
            if (version != _version)
            {
                return !Exhausted;
            }

            if (!_sessionExhausted)
            {
                var next = _session!.NextHost();
                if (next is not null)
                {
                    _primaryUrl = next.VideoUrl;
                    _secondaryUrl = _secondary is null ? null : next.AudioUrl ?? _secondary.Source.BaseUrl;
                    _version++;
                    return true;
                }

                _sessionExhausted = true;
                _issuedIndex = -1;
            }

            var index = _issuedIndex + 1;
            if (index >= Math.Max(_primaryIssued.Count, _secondaryIssued.Count))
            {
                Exhausted = true;
                return false;
            }

            _issuedIndex = index;
            _primaryUrl = _primaryIssued[Math.Min(index, _primaryIssued.Count - 1)];
            _secondaryUrl = _secondaryIssued.Count == 0 ? null : _secondaryIssued[Math.Min(index, _secondaryIssued.Count - 1)];
            _version++;
            return true;
        }
    }

    public void Dispose() => _session?.Dispose();

    public static string HostOf(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : "?";

    private static string Mangle(string url) => SignatureParameter().Replace(url, m => m.Groups[1].Value + "0");

    [GeneratedRegex("([?&](?:upsig|deadline)=)[^&]*")]
    private static partial Regex SignatureParameter();
}

/// <summary>
/// The routes currently used by a transfer. A refresh re-resolves the play URL once for all workers that observed
/// the same expired routes.
/// </summary>
internal sealed class RouteHolder : IDisposable
{
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly Func<CancellationToken, Task<MediaRoutes>> _resolve;
    private MediaRoutes _current;

    public RouteHolder(MediaRoutes initial, Func<CancellationToken, Task<MediaRoutes>> resolve)
    {
        _current = initial;
        _resolve = resolve;
    }

    public MediaRoutes Current => Volatile.Read(ref _current);

    public int RefreshCount { get; private set; }

    public DateTimeOffset LastRefreshAt { get; private set; } = DateTimeOffset.UtcNow;

    /// <summary>Replaces <paramref name="seen"/> with a freshly resolved response, unless another worker already did.</summary>
    public async Task RefreshAsync(MediaRoutes seen, CancellationToken cancellationToken)
    {
        await _refreshGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!ReferenceEquals(Current, seen))
            {
                return;
            }

            var next = await _resolve(cancellationToken).ConfigureAwait(false);
            var old = Interlocked.Exchange(ref _current, next);
            RefreshCount++;
            LastRefreshAt = DateTimeOffset.UtcNow;
            old.Dispose();
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    public void Dispose()
    {
        Current.Dispose();
        _refreshGate.Dispose();
    }
}
