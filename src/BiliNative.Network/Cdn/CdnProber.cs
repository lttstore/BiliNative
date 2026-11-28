using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using BiliNative.Network.Models;

namespace BiliNative.Network.Cdn;

/// <summary>One Range GET to run against a candidate.</summary>
internal sealed record CdnProbeSpec(
    string Host,
    CdnCandidateSource Source,
    string Url,
    bool IssuedUrl,
    ByteRange Range,
    CdnBenchmarkStage Stage,
    TimeSpan Timeout);

/// <summary>Range GET probes with the same headers the player sends.</summary>
internal sealed class CdnProber
{
    private readonly HttpClient _http;
    private readonly TimeProvider _time;
    private readonly string? _userAgent;
    private readonly Uri _referer;

    public CdnProber(HttpClient http, TimeProvider time, string? userAgent, string referer)
    {
        _http = http;
        _time = time;
        _userAgent = userAgent;
        _referer = new Uri(referer, UriKind.Absolute);
    }

    /// <summary>Builds a GET for a stream URL carrying the player's headers.</summary>
    public HttpRequestMessage CreateRequest(string url, ByteRange range)
    {
        // HTTP/1.1 like mpv/ffmpeg, so TTFB includes the same TCP + TLS setup the player pays.
        var request = new HttpRequestMessage(HttpMethod.Get, url)
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
        };
        request.Headers.Range = new RangeHeaderValue(range.Start, range.End);
        request.Headers.Referrer = _referer;
        request.Headers.TryAddWithoutValidation("Accept", "*/*");
        if (!string.IsNullOrEmpty(_userAgent))
        {
            request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
        }

        return request;
    }

    /// <summary>Runs one probe. Never throws except when <paramref name="cancellationToken"/> is cancelled.</summary>
    public async Task<CdnBenchmarkResult> ProbeAsync(CdnProbeSpec spec, CancellationToken cancellationToken)
    {
        var maxBytes = spec.Range.Length;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(spec.Timeout);
        var started = _time.GetTimestamp();
        var status = 0;
        double? ttfb = null;
        try
        {
            using var request = CreateRequest(spec.Url, spec.Range);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            ttfb = ElapsedMs(started);
            status = (int)response.StatusCode;
            var finalHost = response.RequestMessage?.RequestUri?.IdnHost.ToLowerInvariant();
            if (!response.IsSuccessStatusCode)
            {
                return Failure(spec, status, ttfb.Value, $"HTTP {status}", finalHost);
            }

            var mediaType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
            if (mediaType.Contains("text/html", StringComparison.OrdinalIgnoreCase) ||
                mediaType.Contains("application/json", StringComparison.OrdinalIgnoreCase))
            {
                return Failure(spec, status, ttfb.Value, $"not media ({mediaType})", finalHost);
            }

            if (response.StatusCode != HttpStatusCode.PartialContent)
            {
                // A host that ignores Range cannot serve DASH segments to the player.
                return Failure(spec, status, ttfb.Value, $"Range not honoured (HTTP {status})", finalHost);
            }

            long bytes = 0;
            var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            try
            {
                await using var body = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                while (bytes < maxBytes)
                {
                    var read = await body.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, maxBytes - bytes)), timeout.Token)
                        .ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }

                    bytes += read;
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            var duration = Math.Max(ElapsedMs(started), 1);
            return new CdnBenchmarkResult
            {
                Host = spec.Host,
                Stage = spec.Stage,
                Source = spec.Source,
                Ok = bytes > 0,
                StatusCode = status,
                Bytes = bytes,
                TtfbMs = Math.Round(ttfb.Value),
                DurationMs = Math.Round(duration),
                Mbps = Math.Round(bytes * 8 / duration / 1000, 2),
                IssuedUrl = spec.IssuedUrl,
                FinalHost = finalHost,
                Error = bytes > 0 ? null : "empty body",
                MeasuredAt = _time.GetUtcNow(),
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Failure(spec, status, ttfb ?? ElapsedMs(started), "timeout", null);
        }
        catch (HttpRequestException ex)
        {
            return Failure(spec, status, ttfb ?? ElapsedMs(started), ex.HttpRequestError == HttpRequestError.Unknown ? ex.Message : ex.HttpRequestError.ToString(), null);
        }
        catch (IOException ex)
        {
            return Failure(spec, status, ttfb ?? ElapsedMs(started), ex.Message, null);
        }
    }

    /// <summary>Starts every probe, at most <paramref name="concurrency"/> at a time; tasks are in spec order.</summary>
    public List<Task<CdnBenchmarkResult>> Start(IReadOnlyList<CdnProbeSpec> specs, int concurrency, CancellationToken cancellationToken)
    {
        var gate = new SemaphoreSlim(Math.Max(concurrency, 1));
        var tasks = new List<Task<CdnBenchmarkResult>>(specs.Count);
        foreach (var spec in specs)
        {
            tasks.Add(RunGatedAsync(spec));
        }

        _ = Task.WhenAll(tasks).ContinueWith(_ => gate.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return tasks;

        async Task<CdnBenchmarkResult> RunGatedAsync(CdnProbeSpec spec)
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return await ProbeAsync(spec, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
        }
    }

    private double ElapsedMs(long started) => _time.GetElapsedTime(started).TotalMilliseconds;

    private CdnBenchmarkResult Failure(CdnProbeSpec spec, int status, double ttfbMs, string error, string? finalHost) => new()
    {
        Host = spec.Host,
        Stage = spec.Stage,
        Source = spec.Source,
        Ok = false,
        StatusCode = status,
        TtfbMs = Math.Round(ttfbMs),
        IssuedUrl = spec.IssuedUrl,
        FinalHost = finalHost,
        Error = error,
        MeasuredAt = _time.GetUtcNow(),
    };
}
