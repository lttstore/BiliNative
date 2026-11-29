using System.Text.Json.Serialization.Metadata;
using BiliNative.Network.Internal.Json;
using BiliNative.Network.Session;
using BiliNative.Network.Signing;

namespace BiliNative.Network.Internal;

/// <summary>
/// Sends API requests through the session: bootstrap on demand, WBI / dm_img decoration, and a single
/// re-bootstrap + backoff retry when risk control (-352 / -412 / HTTP 412) answers. Never loops.
/// </summary>
internal sealed class BiliTransport
{
    private readonly HttpClient _http;
    private readonly BiliSession _session;
    private readonly BiliClientOptions _options;

    public BiliTransport(HttpClient http, BiliSession session, BiliClientOptions options)
    {
        _http = http;
        _session = session;
        _options = options;
    }

    public async Task<T> GetDataAsync<T>(BiliRequest request, JsonTypeInfo<BiliResponse<T>> typeInfo, CancellationToken cancellationToken)
        where T : BiliPayload
    {
        var response = await SendAsync(request, typeInfo, cancellationToken).ConfigureAwait(false);
        return response.Data!;
    }

    public Task<TEnvelope> SendAsync<TEnvelope>(BiliRequest request, JsonTypeInfo<TEnvelope> typeInfo, CancellationToken cancellationToken)
        where TEnvelope : BiliEnvelope
        => RunAsync(
            request,
            url => BiliHttp.SendAsync(_http, request.Method, url, typeInfo, request.AcceptNonZeroCode, cancellationToken, BuildForm(request), request.Referrer, request.JsonBody),
            cancellationToken);

    /// <summary>Sends a GET whose successful answer is a binary (protobuf) body; JSON error envelopes are raised as <see cref="BiliApiException"/>.</summary>
    public Task<byte[]> GetBytesAsync(BiliRequest request, CancellationToken cancellationToken)
        => RunAsync(request, url => BiliHttp.GetBytesAsync(_http, url, cancellationToken), cancellationToken);

    private async Task<T> RunAsync<T>(BiliRequest request, Func<string, Task<T>> send, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            await _session.EnsureReadyAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var result = await send(BuildUrl(request)).ConfigureAwait(false);
                if (attempt > 0)
                {
                    _session.Log($"{BiliHttp.GetEndpoint(request.Url)} passed on the retry");
                }
                return result;
            }
            catch (BiliApiException ex) when (ex.IsRiskControl && attempt > 0)
            {
                _session.Log($"{ex.Endpoint} answered {ex.Code} again on the retry; giving up");
                throw;
            }
            catch (BiliApiException ex) when (ex.IsRiskControl)
            {
                var delay = GetBackoff(ex);
                _session.Log($"{ex.Endpoint} answered {ex.Code}; re-bootstrapping, retrying once in {delay.TotalMilliseconds:0} ms");
                await _session.RecoverFromRiskControlAsync(cancellationToken).ConfigureAwait(false);
                await Task.Delay(delay, _options.TimeProvider, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private string BuildUrl(BiliRequest request)
    {
        var query = request.Query.Clone();
        request.ConfigureQuery?.Invoke(query, _session);
        if (request.IncludeDmImg)
        {
            DmImgParameters.Append(query, _session.RequiredIdentity.WebGlRenderer);
        }

        var queryString = request.SignWbi
            ? WbiSigner.Sign(query, _session.MixinKey, _options.TimeProvider.GetUtcNow().ToUnixTimeSeconds())
            : query.ToString();
        return queryString.Length == 0 ? request.Url : request.Url + "?" + queryString;
    }

    private string? BuildForm(BiliRequest request)
    {
        if (request.Form is null && request.CsrfField is null)
        {
            return null;
        }
        var form = request.Form?.Clone() ?? new QueryParameters();
        if (request.CsrfField is { } field)
        {
            form.Add(field, _session.CsrfToken ?? string.Empty);
        }
        return form.ToString();
    }

    private static TimeSpan GetBackoff(BiliApiException error)
    {
        // The gateway block (412) is stickier than a signature rejection (-352), so wait longer before the retry.
        var baseDelay = error.Code == BiliErrorCodes.RequestIntercepted ? 3000 : 1000;
        return TimeSpan.FromMilliseconds(baseDelay + Random.Shared.Next(0, 1000));
    }
}
