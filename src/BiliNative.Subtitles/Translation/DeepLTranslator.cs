using System.Net.Http.Headers;
using System.Text.Json;
using BiliNative.Subtitles.Services;

namespace BiliNative.Subtitles.Translation;

/// <summary>Settings of the DeepL API.</summary>
public sealed record DeepLOptions
{
    public const string FreeEndpoint = "https://api-free.deepl.com";
    public const string ProEndpoint = "https://api.deepl.com";

    public required string ApiKey { get; init; }

    /// <summary>Base address; null picks the Free API for keys ending in <c>:fx</c> and the Pro API otherwise.</summary>
    public string? Endpoint { get; init; }

    public int RequestsPerMinute { get; init; } = 30;

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(60);
}

/// <summary>
/// Translates through DeepL <c>POST /v2/translate</c> (JSON body, <c>Authorization: DeepL-Auth-Key</c>). The lines
/// spoken before go in <c>context</c>, which DeepL uses for disambiguation without translating or billing it.
/// </summary>
public sealed class DeepLTranslator : ITranslator
{
    /// <summary>DeepL limits a request body to 128 KiB; subtitle batches stay far below it at this size.</summary>
    private const int BatchSize = 50;

    private readonly HttpClient _http;
    private readonly DeepLOptions _options;
    private readonly string _key;
    private readonly Uri _base;

    public DeepLTranslator(HttpClient http, DeepLOptions options)
    {
        _http = http;
        _options = options;
        _key = ServiceHttp.RequireKey(options.ApiKey);
        _base = ServiceHttp.ParseEndpoint(options.Endpoint, DefaultEndpointFor(_key));
        CacheKey = $"deepl|{_base.GetLeftPart(UriPartial.Path).TrimEnd('/')}";
    }

    /// <summary>DeepL Free keys end in <c>:fx</c> and are only accepted by the Free API host.</summary>
    public static string DefaultEndpointFor(string apiKey) =>
        apiKey.Trim().EndsWith(":fx", StringComparison.Ordinal) ? DeepLOptions.FreeEndpoint : DeepLOptions.ProEndpoint;

    public string CacheKey { get; }

    public int RequestsPerMinute => _options.RequestsPerMinute;

    public int MaxBatchSize => BatchSize;

    public Uri BaseAddress => _base;

    public async Task<IReadOnlyList<string>> TranslateAsync(
        IReadOnlyList<string> lines, IReadOnlyList<string> context, TranslationLanguage target, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, ServiceHttp.Combine(_base, "v2/translate"))
        {
            Content = JsonBody.Create(w =>
            {
                w.WriteStartObject();
                w.WriteStartArray("text");
                foreach (var line in lines)
                {
                    w.WriteStringValue(line);
                }

                w.WriteEndArray();
                w.WriteString("target_lang", target.DeepLCode);
                if (context.Count > 0)
                {
                    w.WriteString("context", string.Join('\n', context));
                }

                // Each subtitle line is translated as one unit.
                w.WriteString("split_sentences", "0");
                w.WriteBoolean("preserve_formatting", true);
                w.WriteEndObject();
            }),
        };
        Authorize(request);
        using var document = await ServiceHttp.SendForJsonAsync(_http, request, _key, _options.Timeout, cancellationToken).ConfigureAwait(false);
        return Parse(document.RootElement, lines.Count);
    }

    /// <summary>Calls <c>GET /v2/usage</c>, which checks the key without translating anything.</summary>
    public async Task TestAsync(CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ServiceHttp.Combine(_base, "v2/usage"));
        Authorize(request);
        using var document = await ServiceHttp.SendForJsonAsync(_http, request, _key, _options.Timeout, cancellationToken).ConfigureAwait(false);
        if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("character_limit", out _))
        {
            throw new SubtitleServiceException(ServiceErrorKind.InvalidResponse, "The usage response has no character_limit.");
        }
    }

    private void Authorize(HttpRequestMessage request) =>
        request.Headers.Authorization = new AuthenticationHeaderValue("DeepL-Auth-Key", _key);

    internal static IReadOnlyList<string> Parse(JsonElement root, int expected)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("translations", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            throw new SubtitleServiceException(ServiceErrorKind.InvalidResponse, "The response has no translations array.");
        }

        var result = new List<string>(expected);
        foreach (var item in items.EnumerateArray())
        {
            result.Add(item.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() ?? string.Empty : string.Empty);
        }

        if (result.Count != expected)
        {
            throw new SubtitleServiceException(ServiceErrorKind.InvalidResponse, $"{result.Count} translations for {expected} lines.");
        }

        return result;
    }
}
