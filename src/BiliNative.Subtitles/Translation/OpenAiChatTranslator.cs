using System.Net.Http.Headers;
using System.Text.Json;
using BiliNative.Subtitles.Services;

namespace BiliNative.Subtitles.Translation;

/// <summary>
/// OpenAI Chat Completions: <c>POST {base}/chat/completions</c> with <c>Authorization: Bearer</c>, a system and a user
/// message and <c>response_format: json_object</c>; the reply is <c>choices[0].message.content</c>. No temperature or
/// token limit is sent, since reasoning models reject non-default values.
/// </summary>
public sealed class OpenAiChatTranslator(HttpClient http, LanguageModelOptions options)
    : LanguageModelTranslator(http, options, DefaultEndpoint, "openai-chat")
{
    public const string DefaultEndpoint = "https://api.openai.com/v1";

    public Uri RequestUri => Resolve("chat/completions");

    private protected override async Task<string?> CompleteAsync(string system, string user, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, RequestUri)
        {
            Content = JsonBody.Create(w =>
            {
                w.WriteStartObject();
                w.WriteString("model", Model);
                w.WriteStartArray("messages");
                w.WriteStartObject();
                w.WriteString("role", "system");
                w.WriteString("content", system);
                w.WriteEndObject();
                w.WriteStartObject();
                w.WriteString("role", "user");
                w.WriteString("content", user);
                w.WriteEndObject();
                w.WriteEndArray();
                w.WriteStartObject("response_format");
                w.WriteString("type", "json_object");
                w.WriteEndObject();
                w.WriteEndObject();
            }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Key);
        using var document = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        return ReadContent(document.RootElement);
    }

    internal static string? ReadContent(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("choices", out var choices) ||
            choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
        {
            throw new SubtitleServiceException(ServiceErrorKind.InvalidResponse, "The response has no choices.");
        }

        var message = choices[0].TryGetProperty("message", out var m) ? m : default;
        if (message.ValueKind != JsonValueKind.Object)
        {
            throw new SubtitleServiceException(ServiceErrorKind.InvalidResponse, "The first choice has no message.");
        }

        if (message.TryGetProperty("refusal", out var refusal) && refusal.ValueKind == JsonValueKind.String)
        {
            throw new SubtitleServiceException(ServiceErrorKind.BadRequest, "The model refused: " + refusal.GetString());
        }

        return message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String ? content.GetString() : null;
    }
}
