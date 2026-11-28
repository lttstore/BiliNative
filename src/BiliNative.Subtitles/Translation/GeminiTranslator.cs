using System.Text;
using System.Text.Json;
using BiliNative.Subtitles.Services;

namespace BiliNative.Subtitles.Translation;

/// <summary>
/// Gemini generateContent: <c>POST {base}/v1beta/models/{model}:generateContent</c> with the key in the
/// <c>x-goog-api-key</c> header, <c>systemInstruction</c>, one user turn and <c>responseMimeType: application/json</c>.
/// The reply is the text of <c>candidates[0].content.parts</c>, without parts marked <c>thought</c>.
/// </summary>
public sealed class GeminiTranslator(HttpClient http, LanguageModelOptions options)
    : LanguageModelTranslator(http, options, DefaultEndpoint, "gemini")
{
    public const string DefaultEndpoint = "https://generativelanguage.googleapis.com";

    public Uri RequestUri
    {
        get
        {
            var model = Model.StartsWith("models/", StringComparison.Ordinal) ? Model["models/".Length..] : Model;
            var path = $"models/{Uri.EscapeDataString(model)}:generateContent";
            var current = BaseAddress.AbsolutePath.TrimEnd('/');
            return current.EndsWith("/v1beta", StringComparison.OrdinalIgnoreCase) || current.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)
                ? ServiceHttp.Combine(BaseAddress, path)
                : ServiceHttp.Combine(BaseAddress, "v1beta/" + path);
        }
    }

    private protected override async Task<string?> CompleteAsync(string system, string user, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, RequestUri)
        {
            Content = JsonBody.Create(w =>
            {
                w.WriteStartObject();
                w.WriteStartObject("systemInstruction");
                WriteParts(w, system);
                w.WriteEndObject();
                w.WriteStartArray("contents");
                w.WriteStartObject();
                w.WriteString("role", "user");
                WriteParts(w, user);
                w.WriteEndObject();
                w.WriteEndArray();
                w.WriteStartObject("generationConfig");
                w.WriteString("responseMimeType", "application/json");
                w.WriteEndObject();
                w.WriteEndObject();
            }),
        };
        request.Headers.Add("x-goog-api-key", Key);
        using var document = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        return ReadText(document.RootElement);
    }

    private static void WriteParts(Utf8JsonWriter w, string text)
    {
        w.WriteStartArray("parts");
        w.WriteStartObject();
        w.WriteString("text", text);
        w.WriteEndObject();
        w.WriteEndArray();
    }

    internal static string? ReadText(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new SubtitleServiceException(ServiceErrorKind.InvalidResponse, "The response is not an object.");
        }

        if (!root.TryGetProperty("candidates", out var candidates) || candidates.ValueKind != JsonValueKind.Array || candidates.GetArrayLength() == 0)
        {
            var reason = root.TryGetProperty("promptFeedback", out var feedback) && feedback.TryGetProperty("blockReason", out var block)
                ? block.GetString()
                : null;
            throw reason is null
                ? new SubtitleServiceException(ServiceErrorKind.InvalidResponse, "The response has no candidates.")
                : new SubtitleServiceException(ServiceErrorKind.BadRequest, "The request was blocked: " + reason);
        }

        var candidate = candidates[0];
        var text = new StringBuilder();
        if (candidate.TryGetProperty("content", out var content) && content.TryGetProperty("parts", out var parts) && parts.ValueKind == JsonValueKind.Array)
        {
            foreach (var part in parts.EnumerateArray())
            {
                var thought = part.TryGetProperty("thought", out var flag) && flag.ValueKind == JsonValueKind.True;
                if (!thought && part.TryGetProperty("text", out var value) && value.ValueKind == JsonValueKind.String)
                {
                    text.Append(value.GetString());
                }
            }
        }

        if (text.Length == 0 && candidate.TryGetProperty("finishReason", out var finish) && finish.ValueKind == JsonValueKind.String)
        {
            throw new SubtitleServiceException(ServiceErrorKind.BadRequest, "The model stopped without text: " + finish.GetString());
        }

        return text.ToString();
    }
}
