using System.Text.Encodings.Web;
using System.Text.Json;

namespace BiliNative.Subtitles.Services;

/// <summary>Builds a JSON request body with <see cref="Utf8JsonWriter"/> (no reflection-based serialization).</summary>
internal static class JsonBody
{
    private static readonly JsonWriterOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static ByteArrayContent Create(Action<Utf8JsonWriter> write)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, Options))
        {
            write(writer);
        }

        var content = new ByteArrayContent(buffer.ToArray());
        content.Headers.ContentType = ServiceHttp.JsonContentType;
        return content;
    }
}
