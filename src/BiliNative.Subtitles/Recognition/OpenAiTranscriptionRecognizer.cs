using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using BiliNative.Subtitles.Services;

namespace BiliNative.Subtitles.Recognition;

/// <summary>Settings of an OpenAI-compatible <c>/audio/transcriptions</c> service (OpenAI, Groq, speaches, whisper.cpp, gateways).</summary>
public sealed record OpenAiTranscriptionOptions
{
    /// <summary>
    /// Base address such as <c>https://api.groq.com/openai/v1</c>, to which <c>/audio/transcriptions</c> is appended;
    /// an address already ending in <c>/audio/transcriptions</c> or <c>/inference</c> (whisper.cpp) is used as is.
    /// </summary>
    public required string Endpoint { get; init; }

    /// <summary>Sent as a bearer token; self-hosted servers may need none.</summary>
    public string? ApiKey { get; init; }

    public required string Model { get; init; }

    /// <summary>ISO-639-1 language of the speech; null lets the service detect it.</summary>
    public string? Language { get; init; }

    public int RequestsPerMinute { get; init; } = 20;

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(120);
}

/// <summary>
/// Transcribes through <c>POST /audio/transcriptions</c> (multipart) with <c>response_format=verbose_json</c> and
/// segment timestamps, as documented by OpenAI and implemented by Groq, speaches and whisper.cpp.
/// </summary>
public sealed class OpenAiTranscriptionRecognizer : ISpeechRecognizer
{
    /// <summary>Whisper's own rule for a segment that is most likely not speech (no_speech_threshold, logprob_threshold).</summary>
    private const double NoSpeechThreshold = 0.6;
    private const double LogProbThreshold = -1.0;

    private readonly HttpClient _http;
    private readonly OpenAiTranscriptionOptions _options;
    private readonly Uri _url;

    public OpenAiTranscriptionRecognizer(HttpClient http, OpenAiTranscriptionOptions options)
    {
        _http = http;
        _options = options;
        if (string.IsNullOrWhiteSpace(options.Model))
        {
            throw new SubtitleServiceException(ServiceErrorKind.Configuration, "No model is set.");
        }

        var endpoint = ServiceHttp.ParseEndpoint(options.Endpoint, options.Endpoint);
        var path = endpoint.AbsolutePath.TrimEnd('/');
        _url = path.EndsWith("/audio/transcriptions", StringComparison.OrdinalIgnoreCase) || path.EndsWith("/inference", StringComparison.OrdinalIgnoreCase)
            ? endpoint
            : ServiceHttp.Combine(endpoint, "audio/transcriptions");
        CacheKey = $"openai-transcriptions|{_url.GetLeftPart(UriPartial.Path)}|{options.Model.Trim()}|{options.Language ?? "auto"}";
    }

    public string CacheKey { get; }

    public int RequestsPerMinute => _options.RequestsPerMinute;

    /// <summary>The address requests are sent to.</summary>
    public Uri RequestUri => _url;

    public async Task<IReadOnlyList<SubtitleCue>> TranscribeAsync(AudioClip clip, CancellationToken cancellationToken)
    {
        using var document = await SendAsync(clip, cancellationToken).ConfigureAwait(false);
        return Parse(document.RootElement, clip.Duration);
    }

    public async Task TestAsync(CancellationToken cancellationToken)
    {
        using var document = await SendAsync(SilentClip.Create(), cancellationToken).ConfigureAwait(false);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("segments", out var segments) || segments.ValueKind != JsonValueKind.Array)
        {
            throw new SubtitleServiceException(ServiceErrorKind.NoTimestamps, "The service answered without a segments array (verbose_json is not supported).");
        }
    }

    private async Task<JsonDocument> SendAsync(AudioClip clip, CancellationToken cancellationToken)
    {
        var key = string.IsNullOrWhiteSpace(_options.ApiKey) ? null : _options.ApiKey.Trim();
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(clip.Data);
        file.Headers.ContentType = new MediaTypeHeaderValue(clip.ContentType);
        form.Add(file, "file", clip.FileName);
        form.Add(new StringContent(_options.Model.Trim()), "model");
        form.Add(new StringContent("verbose_json"), "response_format");
        form.Add(new StringContent("segment"), "timestamp_granularities[]");
        form.Add(new StringContent("0"), "temperature");
        if (!string.IsNullOrWhiteSpace(_options.Language))
        {
            form.Add(new StringContent(_options.Language.Trim()), "language");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, _url) { Content = form };
        if (key is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }

        return await ServiceHttp.SendForJsonAsync(_http, request, key, _options.Timeout, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads <c>segments[].start/end/text</c> (seconds). A response with text but no segments (services that ignore
    /// verbose_json) cannot be timed and fails with <see cref="ServiceErrorKind.NoTimestamps"/>.
    /// </summary>
    internal static IReadOnlyList<SubtitleCue> Parse(JsonElement root, double clipDuration)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new SubtitleServiceException(ServiceErrorKind.InvalidResponse, "The transcription response is not an object.");
        }

        if (!root.TryGetProperty("segments", out var segments) || segments.ValueKind != JsonValueKind.Array)
        {
            var text = root.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            if (string.IsNullOrWhiteSpace(text))
            {
                return [];
            }

            throw new SubtitleServiceException(ServiceErrorKind.NoTimestamps, "The service returned text without segment timestamps.");
        }

        var items = new List<(double, double, string?)>();
        foreach (var segment in segments.EnumerateArray())
        {
            if (segment.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var start = Number(segment, "start");
            var end = Number(segment, "end");
            if (start is null || end is null)
            {
                throw new SubtitleServiceException(ServiceErrorKind.InvalidResponse, "A segment has no start or end time.");
            }

            if (Number(segment, "no_speech_prob") > NoSpeechThreshold && Number(segment, "avg_logprob") < LogProbThreshold)
            {
                continue;
            }

            items.Add((start.Value, end.Value, segment.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null));
        }

        return TranscriptText.ToCues(items, clipDuration);
    }

    private static double? Number(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number => value.GetDouble(),
            JsonValueKind.String when double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null,
        };
    }
}
