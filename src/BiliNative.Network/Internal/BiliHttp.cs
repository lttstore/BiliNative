using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using BiliNative.Network.Internal.Json;

namespace BiliNative.Network.Internal;

/// <summary>Single request/response round trip with bilibili envelope validation. No retries.</summary>
internal static class BiliHttp
{
    public static async Task<TEnvelope> SendAsync<TEnvelope>(
        HttpClient http,
        HttpMethod method,
        string url,
        JsonTypeInfo<TEnvelope> typeInfo,
        bool acceptNonZeroCode,
        CancellationToken cancellationToken,
        string? form = null,
        Uri? referrer = null,
        string? json = null)
        where TEnvelope : BiliEnvelope
    {
        var endpoint = GetEndpoint(url);
        // A hand-built HttpRequestMessage defaults to HTTP/1.1; carry over the client's HTTP/2 preference.
        using var request = new HttpRequestMessage(method, url)
        {
            Version = http.DefaultRequestVersion,
            VersionPolicy = http.DefaultVersionPolicy,
        };
        if (referrer is not null)
        {
            // Request headers take precedence over the client's defaults of the same name.
            request.Headers.Referrer = referrer;
            request.Headers.TryAddWithoutValidation("Origin", referrer.GetLeftPart(UriPartial.Authority));
        }
        if (method == HttpMethod.Post)
        {
            request.Content = json is not null
                ? new StringContent(json, System.Text.Encoding.UTF8, "application/json")
                : form is null
                    ? new ByteArrayContent([])
                    : new StringContent(form, System.Text.Encoding.UTF8, "application/x-www-form-urlencoded");
        }

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        var status = response.StatusCode;

        if (status == HttpStatusCode.PreconditionFailed)
        {
            throw new BiliApiException(BiliErrorCodes.RequestIntercepted, "Request blocked by the security gateway", endpoint, status);
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new BiliApiException(-(int)status, response.ReasonPhrase, endpoint, status);
        }

        TEnvelope? envelope;
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            envelope = await JsonSerializer.DeserializeAsync(stream, typeInfo, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            throw new BiliApiException(BiliErrorCodes.InvalidResponse, "Malformed JSON response", endpoint, status, ex);
        }

        if (envelope is null)
        {
            throw new BiliApiException(BiliErrorCodes.InvalidResponse, "Empty response", endpoint, status);
        }

        var code = envelope.GetCode();
        if (code != 0 && !acceptNonZeroCode)
        {
            throw new BiliApiException(code, envelope.GetMessage(), endpoint, status);
        }

        if (code == 0 && envelope.IsVoucherChallenge())
        {
            throw new BiliApiException(BiliErrorCodes.RiskControl, "Risk control issued a v_voucher challenge", endpoint, status);
        }

        if (!envelope.HasPayload())
        {
            throw new BiliApiException(BiliErrorCodes.InvalidResponse, envelope.GetMessage() ?? "Response has no data", endpoint, status);
        }

        return envelope;
    }

    /// <summary>
    /// GET for endpoints that answer with a binary body on success and a JSON <c>{ code, message }</c> envelope on failure.
    /// </summary>
    public static async Task<byte[]> GetBytesAsync(HttpClient http, string url, CancellationToken cancellationToken)
    {
        var endpoint = GetEndpoint(url);
        using var request = new HttpRequestMessage(HttpMethod.Get, url)
        {
            Version = http.DefaultRequestVersion,
            VersionPolicy = http.DefaultVersionPolicy,
        };
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        var status = response.StatusCode;

        if (status == HttpStatusCode.PreconditionFailed)
        {
            throw new BiliApiException(BiliErrorCodes.RequestIntercepted, "Request blocked by the security gateway", endpoint, status);
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new BiliApiException(-(int)status, response.ReasonPhrase, endpoint, status);
        }

        var body = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (mediaType is not null && mediaType.Contains("json", StringComparison.OrdinalIgnoreCase))
        {
            StatusResponse? envelope;
            try
            {
                envelope = JsonSerializer.Deserialize(body, BiliJsonContext.Default.StatusResponse);
            }
            catch (JsonException ex)
            {
                throw new BiliApiException(BiliErrorCodes.InvalidResponse, "Malformed JSON response", endpoint, status, ex);
            }

            if (envelope is null || envelope.Code != 0)
            {
                throw new BiliApiException(envelope?.Code ?? BiliErrorCodes.InvalidResponse, envelope?.Message, endpoint, status);
            }

            return [];
        }

        return body;
    }

    public static string GetEndpoint(string url)
    {
        var query = url.IndexOf('?');
        var withoutQuery = query >= 0 ? url[..query] : url;
        return Uri.TryCreate(withoutQuery, UriKind.Absolute, out var uri) ? uri.Host + uri.AbsolutePath : withoutQuery;
    }
}
