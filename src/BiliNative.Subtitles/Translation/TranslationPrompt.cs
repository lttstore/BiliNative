using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using BiliNative.Subtitles.Services;

namespace BiliNative.Subtitles.Translation;

/// <summary>
/// The request and reply format shared by the language-model translators: numbered lines in, numbered translations
/// out, as JSON, so that every line maps back to its cue even when the model reorders its answer.
/// </summary>
internal static class TranslationPrompt
{
    public static string SystemText(TranslationLanguage target) =>
        $"You translate video subtitles into {target.PromptName}. The user sends JSON with \"context\" (the lines spoken " +
        "just before, for reference only) and \"lines\" (objects with \"id\" and \"text\"). Translate the text of every line " +
        $"into {target.PromptName}, naturally and consistently with the context; keep names and terms consistent. Do not merge, " +
        "split, drop or reorder lines, and do not translate the context. Reply with JSON only, exactly in the form " +
        "{\"translations\":[{\"id\":1,\"text\":\"...\"}]}, with one entry per input line.";

    public static string UserText(IReadOnlyList<string> lines, IReadOnlyList<string> context)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartObject();
            writer.WriteStartArray("context");
            foreach (var line in context)
            {
                writer.WriteStringValue(line);
            }

            writer.WriteEndArray();
            writer.WriteStartArray("lines");
            for (var i = 0; i < lines.Count; i++)
            {
                writer.WriteStartObject();
                writer.WriteNumber("id", i + 1);
                writer.WriteString("text", lines[i]);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>
    /// Reads the model's reply. Tolerates a code fence or text around the JSON object; fails with
    /// <see cref="ServiceErrorKind.InvalidResponse"/> unless every line has exactly one translation.
    /// </summary>
    public static IReadOnlyList<string> ParseReply(string? reply, int expected)
    {
        if (string.IsNullOrWhiteSpace(reply))
        {
            throw new SubtitleServiceException(ServiceErrorKind.InvalidResponse, "The model returned no text.");
        }

        var start = reply.IndexOf('{');
        var end = reply.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            throw new SubtitleServiceException(ServiceErrorKind.InvalidResponse, "The model reply contains no JSON object.");
        }

        var result = new string?[expected];
        try
        {
            using var document = JsonDocument.Parse(reply.AsMemory(start, end - start + 1));
            if (!document.RootElement.TryGetProperty("translations", out var items) || items.ValueKind != JsonValueKind.Array)
            {
                throw new SubtitleServiceException(ServiceErrorKind.InvalidResponse, "The model reply has no translations array.");
            }

            var position = 0;
            foreach (var item in items.EnumerateArray())
            {
                position++;
                if (item.ValueKind == JsonValueKind.String && items.GetArrayLength() == expected)
                {
                    result[position - 1] = item.GetString();
                    continue;
                }

                if (item.ValueKind != JsonValueKind.Object ||
                    !item.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var id = item.TryGetProperty("id", out var idValue) && idValue.ValueKind == JsonValueKind.Number && idValue.TryGetInt32(out var parsed)
                    ? parsed
                    : position;
                if (id >= 1 && id <= expected)
                {
                    result[id - 1] = text.GetString();
                }
            }
        }
        catch (JsonException)
        {
            throw new SubtitleServiceException(ServiceErrorKind.InvalidResponse, "The model reply is not valid JSON.");
        }

        var missing = Array.FindIndex(result, r => r is null);
        if (missing >= 0)
        {
            throw new SubtitleServiceException(ServiceErrorKind.InvalidResponse, $"The model reply has no translation for line {missing + 1} of {expected}.");
        }

        return [.. result.Select(r => r!.Trim())];
    }
}
