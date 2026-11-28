using System.Globalization;
using System.Text.Json;
using BiliNative.Subtitles.Services;

namespace BiliNative.Subtitles.Recognition;

/// <summary>Settings of Gemini audio transcription through the Interactions API.</summary>
public sealed record GeminiTranscriptionOptions
{
    public const string DefaultEndpoint = "https://generativelanguage.googleapis.com";

    public const string DefaultModel = "gemini-3.5-transcribe";

    /// <summary>
    /// Base address; <c>/v1beta/interactions</c> is appended, only <c>/interactions</c> to an address ending in
    /// <c>/v1beta</c> or <c>/v1</c>, and an address already ending in <c>/interactions</c> is used as is.
    /// </summary>
    public string? Endpoint { get; init; }

    public required string ApiKey { get; init; }

    public required string Model { get; init; }

    /// <summary>Language of the speech (<c>zh</c>, <c>ja</c>, <c>en</c>, <c>ko</c> or a BCP-47 code); null lets the model detect it.</summary>
    public string? Language { get; init; }

    public int RequestsPerMinute { get; init; } = 10;

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(120);
}

/// <summary>
/// Transcribes through Gemini <c>POST /v1beta/interactions</c>: the clip is sent inline as base64 audio, the key goes in
/// <c>x-goog-api-key</c>, and verbatim mode with <c>timestamp_granularities: ["word"]</c> returns <c>word_info</c>
/// annotations whose offsets are grouped into lines by <see cref="WordLines"/>.
/// </summary>
public sealed class GeminiRecognizer : ISpeechRecognizer
{
    private readonly HttpClient _http;
    private readonly GeminiTranscriptionOptions _options;
    private readonly string _key;
    private readonly string _model;
    private readonly string? _languageCode;
    private readonly Uri _url;

    public GeminiRecognizer(HttpClient http, GeminiTranscriptionOptions options)
    {
        _http = http;
        _options = options;
        _key = ServiceHttp.RequireKey(options.ApiKey);
        if (string.IsNullOrWhiteSpace(options.Model))
        {
            throw new SubtitleServiceException(ServiceErrorKind.Configuration, "No model is set.");
        }

        var model = options.Model.Trim();
        _model = model.StartsWith("models/", StringComparison.Ordinal) ? model["models/".Length..] : model;
        _languageCode = LanguageCode(options.Language);
        var endpoint = ServiceHttp.ParseEndpoint(options.Endpoint, GeminiTranscriptionOptions.DefaultEndpoint);
        var path = endpoint.AbsolutePath.TrimEnd('/');
        _url = path.EndsWith("/interactions", StringComparison.OrdinalIgnoreCase)
            ? endpoint
            : path.EndsWith("/v1beta", StringComparison.OrdinalIgnoreCase) || path.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)
                ? ServiceHttp.Combine(endpoint, "interactions")
                : ServiceHttp.Combine(endpoint, "v1beta/interactions");
        CacheKey = $"gemini-interactions|{_url.GetLeftPart(UriPartial.Path)}|{_model}|{_languageCode ?? "auto"}";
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
        Parse(document.RootElement, 1);
    }

    private async Task<JsonDocument> SendAsync(AudioClip clip, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, _url)
        {
            Content = JsonBody.Create(w =>
            {
                w.WriteStartObject();
                w.WriteString("model", _model);
                w.WriteStartArray("input");
                w.WriteStartObject();
                w.WriteString("type", "audio");
                w.WriteString("mime_type", MimeType(clip.ContentType));
                w.WriteBase64String("data", clip.Data);
                w.WriteEndObject();
                w.WriteEndArray();
                w.WriteStartObject("generation_config");
                w.WriteStartObject("transcription_config");
                if (_languageCode is not null)
                {
                    w.WriteStartArray("language_codes");
                    w.WriteStringValue(_languageCode);
                    w.WriteEndArray();
                }

                w.WriteStartObject("mode");
                w.WriteString("type", "verbatim");
                w.WriteStartArray("timestamp_granularities");
                w.WriteStringValue("word");
                w.WriteEndArray();
                w.WriteEndObject();
                w.WriteEndObject();
                w.WriteEndObject();
                w.WriteEndObject();
            }),
        };
        request.Headers.Add("x-goog-api-key", _key);
        return await ServiceHttp.SendForJsonAsync(_http, request, _key, _options.Timeout, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The model's BCP-47 code for the app's short language names; other values are passed on unchanged.</summary>
    internal static string? LanguageCode(string? language) => language?.Trim() switch
    {
        null or "" or "auto" => null,
        "zh" => "cmn-Hans-CN",
        "ja" => "ja-JP",
        "en" => "en-US",
        "ko" => "ko-KR",
        var code => code,
    };

    /// <summary>The Interactions API names M4A <c>audio/m4a</c>; the clips are labelled <c>audio/mp4</c>.</summary>
    internal static string MimeType(string contentType) => contentType.Trim().ToLowerInvariant() switch
    {
        "audio/mp4" or "audio/x-m4a" => "audio/m4a",
        "audio/x-wav" or "audio/wave" => "audio/wav",
        var type => type,
    };

    /// <summary>
    /// Reads <c>steps[].content[].annotations[type=word_info]</c> with <c>text</c>, <c>start_offset</c> and <c>end_offset</c>
    /// (durations such as <c>"1.5s"</c>). An interaction that did not complete is a server failure; text without any
    /// timed word fails with <see cref="ServiceErrorKind.NoTimestamps"/>, and no text at all is silence.
    /// </summary>
    internal static IReadOnlyList<SubtitleCue> Parse(JsonElement root, double clipDuration)
    {
        if (root.ValueKind != JsonValueKind.Object || (!root.TryGetProperty("steps", out _) && !root.TryGetProperty("status", out _)))
        {
            throw new SubtitleServiceException(ServiceErrorKind.InvalidResponse, "The response is not an interaction.");
        }

        if (root.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.String &&
            status.GetString() is { } state && state is not ("completed" or "incomplete"))
        {
            var reason = root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0 &&
                errors[0].TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String
                    ? message.GetString()
                    : null;
            throw new SubtitleServiceException(ServiceErrorKind.Server, reason is null ? $"The interaction is {state}." : $"The interaction is {state}: {reason}");
        }

        var words = new List<TimedWord>();
        var hasText = false;
        if (root.TryGetProperty("steps", out var steps) && steps.ValueKind == JsonValueKind.Array)
        {
            foreach (var step in steps.EnumerateArray())
            {
                if (step.ValueKind != JsonValueKind.Object || Text(step, "type") == "user_input" ||
                    !step.TryGetProperty("content", out var contents) || contents.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var content in contents.EnumerateArray())
                {
                    if (Text(content, "type") != "text")
                    {
                        continue;
                    }

                    hasText |= !string.IsNullOrWhiteSpace(Text(content, "text"));
                    if (!content.TryGetProperty("annotations", out var annotations) || annotations.ValueKind != JsonValueKind.Array)
                    {
                        continue;
                    }

                    foreach (var annotation in annotations.EnumerateArray())
                    {
                        if (Text(annotation, "type") == "word_info" && Text(annotation, "text") is { } text &&
                            Offset(annotation, "start_offset") is { } start && Offset(annotation, "end_offset") is { } end)
                        {
                            words.Add(new TimedWord(start, end, text));
                        }
                    }
                }
            }
        }

        if (words.Count == 0)
        {
            return hasText
                ? throw new SubtitleServiceException(ServiceErrorKind.NoTimestamps, "The service returned text without word timestamps.")
                : [];
        }

        return TranscriptText.ToCues(WordLines.Group(words).Select(line => (line.Start, line.End, (string?)line.Text)), clipDuration);
    }

    /// <summary>A protobuf JSON duration such as <c>"10.5s"</c>, or a plain number of seconds.</summary>
    internal static double? Offset(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number)
        {
            return value.GetDouble();
        }

        if (value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 0 } text)
        {
            return null;
        }

        var number = text.EndsWith('s') ? text.AsSpan(0, text.Length - 1) : text.AsSpan();
        return double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds >= 0 ? seconds : null;
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
