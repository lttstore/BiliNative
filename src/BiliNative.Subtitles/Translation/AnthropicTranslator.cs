using System.Text;
using System.Text.Json;
using BiliNative.Subtitles.Services;

namespace BiliNative.Subtitles.Translation;

/// <summary>
/// Anthropic Messages: <c>POST {base}/v1/messages</c> with <c>x-api-key</c>, <c>anthropic-version</c>, a top-level
/// <c>system</c> and the required <c>max_tokens</c>. The reply is the concatenated <c>text</c> blocks of <c>content</c>;
/// other blocks (such as <c>thinking</c>) are skipped.
/// </summary>
public sealed class AnthropicTranslator(HttpClient http, LanguageModelOptions options)
    : LanguageModelTranslator(http, options, DefaultEndpoint, "anthropic")
{
    public const string DefaultEndpoint = "https://api.anthropic.com";

    /// <summary>
    /// API version sent in <c>anthropic-version</c>. This version keeps the request fields used here valid, and is
    /// accepted by the official API as well as by gateways that forward it.
    /// </summary>
    public const string ApiVersion = "2023-06-01";

    /// <summary>Output budget; models that think before answering spend part of it on thinking.</summary>
    private const int MaxTokens = 8192;

    public Uri RequestUri => BaseAddress.AbsolutePath.TrimEnd('/').EndsWith("/v1", StringComparison.OrdinalIgnoreCase)
        ? Resolve("messages")
        : Resolve("v1/messages");

    private protected override async Task<string?> CompleteAsync(string system, string user, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, RequestUri)
        {
            Content = JsonBody.Create(w =>
            {
                w.WriteStartObject();
                w.WriteString("model", Model);
                w.WriteNumber("max_tokens", MaxTokens);
                w.WriteString("system", system);
                w.WriteStartArray("messages");
                w.WriteStartObject();
                w.WriteString("role", "user");
                w.WriteString("content", user);
                w.WriteEndObject();
                w.WriteEndArray();
                w.WriteEndObject();
            }),
        };
        request.Headers.Add("x-api-key", Key);
        request.Headers.Add("anthropic-version", ApiVersion);
        using var document = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        return ReadText(document.RootElement);
    }

    internal static string? ReadText(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
        {
            throw new SubtitleServiceException(ServiceErrorKind.InvalidResponse, "The response has no content array.");
        }

        if (root.TryGetProperty("stop_reason", out var stop) && stop.ValueKind == JsonValueKind.String && stop.GetString() == "refusal")
        {
            throw new SubtitleServiceException(ServiceErrorKind.BadRequest, "The model refused to translate.");
        }

        var text = new StringBuilder();
        foreach (var block in content.EnumerateArray())
        {
            if (block.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "text" &&
                block.TryGetProperty("text", out var value) && value.ValueKind == JsonValueKind.String)
            {
                text.Append(value.GetString());
            }
        }

        return text.ToString();
    }
}
