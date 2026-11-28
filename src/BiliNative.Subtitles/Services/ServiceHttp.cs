using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace BiliNative.Subtitles.Services;

/// <summary>Sends one request to a recognition or translation service and maps failures to <see cref="SubtitleServiceException"/>.</summary>
internal static class ServiceHttp
{
    private const int MaxMessageLength = 300;

    /// <summary>Longest delay taken from a response; a longer one is treated as "try much later".</summary>
    private static readonly TimeSpan MaxRetryAfter = TimeSpan.FromMinutes(5);

    /// <summary>Sends the request and parses a successful response body as JSON.</summary>
    /// <param name="secret">The API key, removed from any error message that echoes it.</param>
    public static async Task<JsonDocument> SendForJsonAsync(
        HttpClient http, HttpRequestMessage request, string? secret, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeoutSource.Token).ConfigureAwait(false);
            var body = await response.Content.ReadAsByteArrayAsync(timeoutSource.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw Classify(response.StatusCode, response.Headers, body, secret);
            }

            try
            {
                return JsonDocument.Parse(body);
            }
            catch (JsonException)
            {
                throw new SubtitleServiceException(ServiceErrorKind.InvalidResponse, "The response is not JSON.", (int)response.StatusCode);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new SubtitleServiceException(ServiceErrorKind.Timeout, $"No response within {timeout.TotalSeconds:0} s.");
        }
        catch (HttpRequestException ex)
        {
            throw new SubtitleServiceException(ServiceErrorKind.Network, Redact(ex.Message, secret), inner: ex);
        }
    }

    internal static SubtitleServiceException Classify(HttpStatusCode status, HttpResponseHeaders headers, byte[] body, string? secret)
    {
        var code = (int)status;
        var (message, errorCode, reason, bodyDelay) = ReadError(body);
        var retryAfter = ReadRetryAfter(headers) ?? bodyDelay;
        var kind = code switch
        {
            401 or 403 => ServiceErrorKind.Unauthorized,
            400 when reason is "API_KEY_INVALID" => ServiceErrorKind.Unauthorized,
            402 or 456 => ServiceErrorKind.QuotaExhausted,
            429 when errorCode is "insufficient_quota" or "quota_exceeded" => ServiceErrorKind.QuotaExhausted,
            429 => ServiceErrorKind.RateLimited,
            404 => ServiceErrorKind.NotFound,
            408 or 529 or >= 500 => ServiceErrorKind.Server,
            _ => ServiceErrorKind.BadRequest,
        };
        var text = string.IsNullOrWhiteSpace(message) ? $"HTTP {code}" : $"HTTP {code}: {message}";
        return new SubtitleServiceException(kind, Redact(text, secret), code, retryAfter);
    }

    /// <summary>
    /// Reads the message, code, reason and requested delay from the error bodies of the supported services:
    /// <c>{error:{message,code,type,details}}</c> (OpenAI, Gemini, Groq; Gemini Interactions uses string codes such as
    /// <c>quota_exceeded</c> and may put the object in a one-element array), <c>{type:"error",error:{type,message}}</c> (Anthropic), <c>{err_code,err_msg}</c> (Deepgram),
    /// <c>{message}</c> (DeepL), <c>{title,detail}</c> (problem+json).
    /// </summary>
    private static (string? Message, string? Code, string? Reason, TimeSpan? RetryAfter) ReadError(byte[] body)
    {
        if (body.Length == 0)
        {
            return (null, null, null, null);
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;

            // Gemini Interactions wraps its error object in an array.
            if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0)
            {
                root = root[0];
            }

            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, null, null, null);
            }

            if (root.TryGetProperty("error", out var error))
            {
                if (error.ValueKind == JsonValueKind.String)
                {
                    return (Trim(error.GetString()), null, null, null);
                }

                if (error.ValueKind == JsonValueKind.Object)
                {
                    var code = Text(error, "code") ?? Text(error, "type") ?? Text(error, "status");
                    return (Trim(Text(error, "message")), code, ReadReason(error), ReadRetryInfo(error));
                }
            }

            var message = Text(root, "err_msg") ?? Text(root, "message") ?? Text(root, "detail") ?? Text(root, "title");
            return (Trim(message), Text(root, "err_code") ?? Text(root, "code"), null, null);
        }
        catch (JsonException)
        {
            return (Trim(Encoding.UTF8.GetString(body, 0, Math.Min(body.Length, MaxMessageLength))), null, null, null);
        }
    }

    /// <summary>Google APIs name the cause in <c>details[@type=google.rpc.ErrorInfo].reason</c>, e.g. <c>API_KEY_INVALID</c>.</summary>
    private static string? ReadReason(JsonElement error)
    {
        if (!error.TryGetProperty("details", out var details) || details.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var detail in details.EnumerateArray())
        {
            if (Text(detail, "reason") is { } reason)
            {
                return reason;
            }
        }

        return null;
    }

    /// <summary>Gemini puts the delay in <c>details[@type=google.rpc.RetryInfo].retryDelay</c> as e.g. "41s".</summary>
    private static TimeSpan? ReadRetryInfo(JsonElement error)
    {
        if (!error.TryGetProperty("details", out var details) || details.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var detail in details.EnumerateArray())
        {
            if (Text(detail, "retryDelay") is { } delay && delay.EndsWith('s') &&
                double.TryParse(delay.AsSpan(0, delay.Length - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) &&
                seconds >= 0)
            {
                return Cap(TimeSpan.FromSeconds(seconds));
            }
        }

        return null;
    }

    private static TimeSpan? ReadRetryAfter(HttpResponseHeaders headers)
    {
        if (headers.RetryAfter is not { } retry)
        {
            return null;
        }

        if (retry.Delta is { } delta)
        {
            return Cap(delta);
        }

        if (retry.Date is { } date)
        {
            var wait = date - DateTimeOffset.UtcNow;
            return Cap(wait < TimeSpan.Zero ? TimeSpan.Zero : wait);
        }

        return null;
    }

    private static TimeSpan Cap(TimeSpan delay) => delay > MaxRetryAfter ? MaxRetryAfter : delay;

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null,
            }
            : null;

    private static string? Trim(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return null;
        }

        message = message.Trim();
        return message.Length > MaxMessageLength ? message[..MaxMessageLength] + "…" : message;
    }

    internal static string Redact(string text, string? secret) =>
        string.IsNullOrEmpty(secret) ? text : text.Replace(secret, "***", StringComparison.Ordinal);

    /// <summary>Joins a configured base address and a path, keeping the base's own path (gateways often add one).</summary>
    internal static Uri Combine(Uri baseAddress, string relative)
    {
        var text = baseAddress.GetLeftPart(UriPartial.Path).TrimEnd('/');
        return new Uri(text + "/" + relative.TrimStart('/'));
    }

    /// <summary>Parses a user-entered service address; only absolute http(s) addresses are accepted.</summary>
    internal static Uri ParseEndpoint(string? value, string fallback)
    {
        var text = string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            throw new SubtitleServiceException(ServiceErrorKind.Configuration, "The service address must be an http or https URL.");
        }

        return uri;
    }

    internal static string RequireKey(string? apiKey) =>
        string.IsNullOrWhiteSpace(apiKey)
            ? throw new SubtitleServiceException(ServiceErrorKind.Configuration, "No API key is set.")
            : apiKey.Trim();

    internal static MediaTypeHeaderValue JsonContentType { get; } = new("application/json") { CharSet = "utf-8" };
}
