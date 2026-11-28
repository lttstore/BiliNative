using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace BiliNative.Subtitles.Smoke;

/// <summary>A request as the fake server received it, with its body read out.</summary>
internal sealed record SeenRequest(HttpMethod Method, Uri Uri, HttpRequestHeaders Headers, string? ContentType, byte[] Body)
{
    public string BodyText => Encoding.UTF8.GetString(Body);

    public string? Header(string name) => Headers.TryGetValues(name, out var values) ? string.Join(",", values) : null;
}

/// <summary>
/// In-process stand-in for a service: every request is recorded and answered by <see cref="Respond"/>, so request
/// structure and response handling are checked without any network traffic.
/// </summary>
internal sealed class FakeServer : HttpMessageHandler
{
    public ConcurrentQueue<SeenRequest> Seen { get; } = new();

    public Func<SeenRequest, HttpResponseMessage> Respond { get; set; } = _ => Json(HttpStatusCode.OK, "{}");

    public SeenRequest Last => Seen.Last();

    public HttpClient Client() => new(this, disposeHandler: false);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        var seen = new SeenRequest(request.Method, request.RequestUri!, request.Headers, request.Content?.Headers.ContentType?.ToString(), body);
        Seen.Enqueue(seen);
        var response = Respond(seen);
        response.RequestMessage = request;
        return response;
    }

    public static HttpResponseMessage Json(HttpStatusCode status, string json, Action<HttpResponseMessage>? configure = null)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        configure?.Invoke(response);
        return response;
    }
}

/// <summary>Serves byte ranges of an in-memory file per host, like a CDN; hosts can refuse or ignore ranges.</summary>
internal sealed class FakeCdn(byte[] file) : HttpMessageHandler
{
    public ConcurrentQueue<(string Host, string? Range)> Seen { get; } = new();

    public HashSet<string> ForbiddenHosts { get; } = [];

    public HashSet<string> RangeIgnoringHosts { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var host = request.RequestUri!.Host;
        var range = request.Headers.Range?.Ranges.FirstOrDefault();
        Seen.Enqueue((host, request.Headers.Range?.ToString()));
        if (ForbiddenHosts.Contains(host))
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden) { RequestMessage = request });
        }

        if (RangeIgnoringHosts.Contains(host) || range is not { From: { } from, To: { } to })
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(file), RequestMessage = request });
        }

        var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
        {
            Content = new ByteArrayContent(file, (int)from, (int)(to - from + 1)),
            RequestMessage = request,
        };
        response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, file.Length);
        return Task.FromResult(response);
    }
}
