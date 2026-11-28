using System.Net.Http.Headers;
using System.Text.Json;
using BiliNative.Subtitles.Services;

namespace BiliNative.Subtitles.Recognition;

/// <summary>Settings of Deepgram pre-recorded transcription.</summary>
public sealed record DeepgramOptions
{
    public const string DefaultEndpoint = "https://api.deepgram.com";

    /// <summary>Base address; <c>/v1/listen</c> is appended.</summary>
    public string? Endpoint { get; init; }

    public required string ApiKey { get; init; }

    /// <summary>Model name, e.g. <c>nova-3</c>. Deepgram falls back to its old <c>base</c> model when none is sent.</summary>
    public required string Model { get; init; }

    /// <summary>BCP-47 language such as <c>zh</c>, <c>ja</c> or <c>en</c>; null enables language detection.</summary>
    public string? Language { get; init; }

    public int RequestsPerMinute { get; init; } = 60;

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(120);
}

/// <summary>
/// Transcribes through Deepgram <c>POST /v1/listen</c>: the raw audio is the request body, the key goes in
/// <c>Authorization: Token</c>, and <c>utterances=true</c> returns sentence-like segments with times in seconds.
/// </summary>
public sealed class DeepgramRecognizer : ISpeechRecognizer
{
    private readonly HttpClient _http;
    private readonly DeepgramOptions _options;
    private readonly string _key;
    private readonly Uri _url;

    public DeepgramRecognizer(HttpClient http, DeepgramOptions options)
    {
        _http = http;
        _options = options;
        _key = ServiceHttp.RequireKey(options.ApiKey);
        if (string.IsNullOrWhiteSpace(options.Model))
        {
            throw new SubtitleServiceException(ServiceErrorKind.Configuration, "No model is set.");
        }

        var endpoint = ServiceHttp.ParseEndpoint(options.Endpoint, DeepgramOptions.DefaultEndpoint);
        var query = $"model={Uri.EscapeDataString(options.Model.Trim())}&smart_format=true&punctuate=true&utterances=true" +
            (string.IsNullOrWhiteSpace(options.Language) ? "&detect_language=true" : $"&language={Uri.EscapeDataString(options.Language.Trim())}");
        _url = new Uri(ServiceHttp.Combine(endpoint, "v1/listen") + "?" + query);
        CacheKey = $"deepgram|{endpoint.GetLeftPart(UriPartial.Path).TrimEnd('/')}|{options.Model.Trim()}|{options.Language ?? "auto"}";
    }

    public string CacheKey { get; }

    public int RequestsPerMinute => _options.RequestsPerMinute;

    public Uri RequestUri => _url;

    public async Task<IReadOnlyList<SubtitleCue>> TranscribeAsync(AudioClip clip, CancellationToken cancellationToken)
    {
        using var document = await SendAsync(clip, cancellationToken).ConfigureAwait(false);
        return Parse(document.RootElement, clip.Duration);
    }

    public async Task TestAsync(CancellationToken cancellationToken)
    {
        using var document = await SendAsync(SilentClip.Create(), cancellationToken).ConfigureAwait(false);
        Parse(document.RootElement, 1);
    }

    private async Task<JsonDocument> SendAsync(AudioClip clip, CancellationToken cancellationToken)
    {
        var content = new ByteArrayContent(clip.Data);
        content.Headers.ContentType = new MediaTypeHeaderValue(clip.ContentType);
        using var request = new HttpRequestMessage(HttpMethod.Post, _url) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Token", _key);
        return await ServiceHttp.SendForJsonAsync(_http, request, _key, _options.Timeout, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads <c>results.utterances[].start/end/transcript</c>; an answer without <c>results</c> is invalid.</summary>
    internal static IReadOnlyList<SubtitleCue> Parse(JsonElement root, double clipDuration)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Object)
        {
            throw new SubtitleServiceException(ServiceErrorKind.InvalidResponse, "The response has no results object.");
        }

        if (!results.TryGetProperty("utterances", out var utterances) || utterances.ValueKind != JsonValueKind.Array)
        {
            throw new SubtitleServiceException(ServiceErrorKind.NoTimestamps, "The response has no utterances.");
        }

        var items = new List<(double, double, string?)>();
        foreach (var utterance in utterances.EnumerateArray())
        {
            if (utterance.TryGetProperty("start", out var start) && start.ValueKind == JsonValueKind.Number &&
                utterance.TryGetProperty("end", out var end) && end.ValueKind == JsonValueKind.Number)
            {
                var text = utterance.TryGetProperty("transcript", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                items.Add((start.GetDouble(), end.GetDouble(), text));
            }
        }

        return TranscriptText.ToCues(items, clipDuration);
    }
}
