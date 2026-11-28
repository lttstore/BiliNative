using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;

namespace BiliNative.Cdn.Smoke;

/// <summary>Answers Range GETs per host with a fixed latency and status, recording what was requested.</summary>
internal sealed class FakeCdnHandler(IReadOnlyDictionary<string, (int DelayMs, HttpStatusCode Status)> hosts) : HttpMessageHandler
{
    private int _requests;

    public int Requests => _requests;

    public ConcurrentQueue<HttpRequestMessage> Seen { get; } = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _requests);
        Seen.Enqueue(request);
        var host = request.RequestUri!.IdnHost;
        var (delay, status) = hosts.TryGetValue(host, out var entry) ? entry : (20, HttpStatusCode.NotFound);
        await Task.Delay(delay, cancellationToken);
        var range = request.Headers.Range?.Ranges.FirstOrDefault();
        var length = range is { From: { } from, To: { } to } ? to - from + 1 : 1024;
        var response = new HttpResponseMessage(status)
        {
            RequestMessage = request,
            Content = new ByteArrayContent(new byte[length]),
        };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
        return response;
    }
}

/// <summary>System clock that can be moved forward, for TTL and cooldown checks.</summary>
internal sealed class ShiftableTimeProvider : TimeProvider
{
    public TimeSpan Offset { get; set; }

    public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Offset;
}
