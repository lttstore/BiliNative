using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.Win32.SafeHandles;

namespace BiliNative.Download.Internal;

/// <summary>HTTP stack used for media transfers.</summary>
internal enum MediaTransport
{
    /// <summary>A dedicated HTTP/1.1 handler with several connections per host.</summary>
    Dedicated,

    /// <summary>The shared HTTP/2 client of <see cref="BiliNative.Network.BiliClient"/>.</summary>
    Shared,
}

/// <summary>The server answered a media request with an error status.</summary>
internal sealed class MediaHttpException : Exception
{
    public MediaHttpException(HttpStatusCode? status, string message)
        : base(message)
    {
        Status = status;
    }

    public HttpStatusCode? Status { get; }

    /// <summary>403 / 404 / 410: the signed URL expired or no longer serves the stream.</summary>
    public bool UrlRejected => Status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.Gone;
}

/// <summary>The size reported by the server differs from the size the transfer was started with.</summary>
internal sealed class StreamSizeChangedException : Exception
{
    public StreamSizeChangedException(StreamRole role, long expected, long actual)
        : base($"{role} stream size changed from {expected} to {actual}")
    {
        Role = role;
        Actual = actual;
    }

    public StreamRole Role { get; }

    public long Actual { get; }
}

/// <summary>Ranged GETs of media blocks written straight into a file at their offset.</summary>
internal sealed class MediaHttp : IDisposable
{
    private const int BufferSize = 256 * 1024;

    private readonly HttpClient _client;
    private readonly bool _ownsClient;
    private readonly Version _version;
    private readonly HttpVersionPolicy _versionPolicy;

    private MediaHttp(HttpClient client, bool ownsClient, Version version, HttpVersionPolicy versionPolicy, MediaTransport kind)
    {
        _client = client;
        _ownsClient = ownsClient;
        _version = version;
        _versionPolicy = versionPolicy;
        Kind = kind;
    }

    public MediaTransport Kind { get; }

    /// <summary>No body bytes for this long aborts the request.</summary>
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(15);

    public static MediaHttp Create(MediaTransport kind, HttpClient shared)
    {
        if (kind == MediaTransport.Shared)
        {
            return new MediaHttp(shared, ownsClient: false, HttpVersion.Version20, HttpVersionPolicy.RequestVersionOrLower, kind);
        }

        // TLS validation stays at the platform default; no certificate callback is installed.
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.None,
            UseCookies = false,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            MaxConnectionsPerServer = 16,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(60),
        };
        var client = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        return new MediaHttp(client, ownsClient: true, HttpVersion.Version11, HttpVersionPolicy.RequestVersionExact, kind);
    }

    /// <summary>
    /// Downloads bytes <paramref name="start"/> to <paramref name="end"/> (inclusive) of <paramref name="url"/>.
    /// <paramref name="openTarget"/> receives the total size from <c>Content-Range</c> and returns the file to write
    /// to and the number of bytes this request must deliver; <paramref name="onBytes"/> reports received bytes.
    /// </summary>
    /// <exception cref="MediaHttpException">Error status, missing range support or a short body.</exception>
    /// <exception cref="TimeoutException">No bytes arrived for <see cref="StallTimeout"/>.</exception>
    /// <exception cref="DownloadFailure">Writing the file failed.</exception>
    public async Task FetchAsync(
        string url,
        long start,
        long end,
        IReadOnlyDictionary<string, string> headers,
        Func<long, (SafeFileHandle File, long Expected)> openTarget,
        Action<int> onBytes,
        CancellationToken cancellationToken)
    {
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stall.CancelAfter(StallTimeout);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url) { Version = _version, VersionPolicy = _versionPolicy };
            foreach (var (name, value) in headers)
            {
                request.Headers.TryAddWithoutValidation(name, value);
            }

            request.Headers.Range = new RangeHeaderValue(start, end);

            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new MediaHttpException(response.StatusCode, $"HTTP {(int)response.StatusCode}");
            }

            if (response.StatusCode != HttpStatusCode.PartialContent || response.Content.Headers.ContentRange is not { Length: { } total, From: { } from } || from != start)
            {
                throw new MediaHttpException(response.StatusCode, "range request not honoured");
            }

            var (file, expected) = openTarget(total);
            await using var body = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
            long received = 0;
            var filled = 0;
            while (true)
            {
                stall.CancelAfter(StallTimeout);
                var read = await body.ReadAsync(buffer.AsMemory(filled, BufferSize - filled), stall.Token).ConfigureAwait(false);
                if (read > 0)
                {
                    read = (int)Math.Min(read, expected - received - filled);
                    filled += read;
                    onBytes(read);
                }

                var finished = read == 0 || received + filled >= expected;
                if (filled > 0 && (filled == BufferSize || finished))
                {
                    await WriteAsync(file, buffer.AsMemory(0, filled), start + received, cancellationToken).ConfigureAwait(false);
                    received += filled;
                    filled = 0;
                }

                if (finished)
                {
                    break;
                }
            }

            if (received != expected)
            {
                throw new MediaHttpException(response.StatusCode, $"body ended after {received} of {expected} bytes");
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"no data for {StallTimeout.TotalSeconds:F0} s");
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public void Dispose()
    {
        if (_ownsClient)
        {
            _client.Dispose();
        }
    }

    private static async ValueTask WriteAsync(SafeFileHandle file, ReadOnlyMemory<byte> data, long offset, CancellationToken cancellationToken)
    {
        try
        {
            await RandomAccess.WriteAsync(file, data, offset, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw DownloadFailure.FromIo(ex);
        }
    }
}
