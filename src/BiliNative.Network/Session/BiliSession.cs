using System.Globalization;
using System.Net;
using BiliNative.Network.Internal;
using BiliNative.Network.Internal.Json;
using BiliNative.Network.Signing;

namespace BiliNative.Network.Session;

/// <summary>
/// Owns the shared cookie jar and the anonymous web session: buvid3/buvid4/b_nut/_uuid/buvid_fp/b_lsid cookies,
/// the bili_ticket and the WBI mixin key. Adding SESSDATA / bili_jct to <see cref="Cookies"/> later turns every
/// request into an authenticated one without other changes.
/// </summary>
public sealed class BiliSession
{
    private const string CookieDomain = ".bilibili.com";
    private static readonly Uri CookieProbeUri = new("https://www.bilibili.com/");
    private static readonly TimeSpan ChinaOffset = TimeSpan.FromHours(8);
    private static readonly TimeSpan TokenRetryDelay = TimeSpan.FromMinutes(10);
    private static readonly string[] AuthCookieNames = ["SESSDATA", "bili_jct", "DedeUserID", "DedeUserID__ckMd5", "sid"];
    private static readonly string[] IdentityCookieNames =
        ["buvid3", "buvid4", "b_nut", "_uuid", "buvid_fp", "b_lsid", "bili_ticket", "bili_ticket_expires"];

    private readonly HttpClient _http;
    private readonly IDeviceIdentityStore _store;
    private readonly BiliClientOptions _options;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private DeviceIdentity? _identity;
    private string? _mixinKey;
    private bool _cookiesApplied;
    private DateTimeOffset _ticketRetryAfter;
    private DateTimeOffset _wbiRetryAfter;
    private DateTimeOffset _lastRecovery = DateTimeOffset.MinValue;

    internal BiliSession(HttpClient http, CookieContainer cookies, IDeviceIdentityStore store, BiliClientOptions options)
    {
        _http = http;
        Cookies = cookies;
        _store = store;
        _options = options;
    }

    /// <summary>Cookie jar shared by every request of the owning <see cref="BiliClient"/>.</summary>
    public CookieContainer Cookies { get; }

    /// <summary>Current device identity; null until the first bootstrap completes.</summary>
    public DeviceIdentity? Identity => Volatile.Read(ref _identity);

    /// <summary>True once a SESSDATA cookie is present.</summary>
    public bool IsAuthenticated => !string.IsNullOrEmpty(GetCookie("SESSDATA"));

    /// <summary>The bili_jct cookie (CSRF token for write APIs) when logged in.</summary>
    public string? CsrfToken => GetCookie("bili_jct");

    internal string MixinKey => _mixinKey ?? throw new InvalidOperationException("Session is not bootstrapped.");

    internal DeviceIdentity RequiredIdentity => _identity ?? throw new InvalidOperationException("Session is not bootstrapped.");

    private DateTimeOffset Now => _options.TimeProvider.GetUtcNow();

    /// <summary>Raised after the login cookies were added, restored or removed.</summary>
    public event Action? AuthenticationChanged;

    /// <summary>The login cookies as they are now, for saving between launches. Treat the values as credentials.</summary>
    public IReadOnlyList<AuthCookie> ExportAuthCookies()
    {
        var cookies = Cookies.GetCookies(CookieProbeUri);
        var result = new List<AuthCookie>();
        foreach (var name in AuthCookieNames)
        {
            if (cookies[name] is { Value.Length: > 0 } cookie)
            {
                result.Add(new AuthCookie(name, cookie.Value, cookie.Expires == DateTime.MinValue ? null : cookie.Expires.ToUniversalTime()));
            }
        }
        return result;
    }

    /// <summary>Restores login cookies saved by <see cref="ExportAuthCookies"/>; expired ones are skipped.</summary>
    public void ImportAuthCookies(IEnumerable<AuthCookie> cookies)
    {
        var now = Now.UtcDateTime;
        foreach (var cookie in cookies)
        {
            if (Array.IndexOf(AuthCookieNames, cookie.Name) < 0 || cookie.ExpiresUtc <= now)
            {
                continue;
            }
            var restored = new Cookie(cookie.Name, cookie.Value, "/", CookieDomain) { Secure = true, HttpOnly = true };
            if (cookie.ExpiresUtc is { } expires)
            {
                restored.Expires = expires;
            }
            Cookies.Add(restored);
        }
        AuthenticationChanged?.Invoke();
    }

    /// <summary>Removes the login cookies, turning the session anonymous again.</summary>
    public void ClearAuthCookies()
    {
        ExpireCookies(AuthCookieNames);
        AuthenticationChanged?.Invoke();
    }

    internal void NotifyAuthenticationChanged() => AuthenticationChanged?.Invoke();

    /// <summary>Returns a cookie value visible to bilibili.com, or null.</summary>
    public string? GetCookie(string name) => Cookies.GetCookies(CookieProbeUri)[name]?.Value;

    /// <summary>
    /// Makes sure the device identity is loaded or created, cookies are applied, bili_ticket is valid and the WBI key
    /// is fresh. Cheap when everything is already valid; every API call runs it implicitly.
    /// </summary>
    public async Task EnsureReadyAsync(CancellationToken cancellationToken = default)
    {
        if (IsReady(Now))
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await PrepareAsync(forceTokens: false, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Forces a new bili_ticket and WBI key, e.g. right after login so the ticket carries the CSRF token.</summary>
    public async Task RefreshTokensAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await PrepareAsync(forceTokens: true, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Discards the persisted device identity and creates a new buvid. Use only when risk control persists.</summary>
    public async Task ResetDeviceIdentityAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ExpireCookies(IdentityCookieNames);
            _identity = await CreateIdentityAsync(cancellationToken).ConfigureAwait(false);
            _cookiesApplied = false;
            _mixinKey = null;
            await PrepareAsync(forceTokens: true, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Re-bootstrap after -352 / -412: new b_lsid, new bili_ticket, re-fetched WBI key. Throttled by
    /// <see cref="BiliClientOptions.RiskControlRecoveryCooldown"/> so concurrent failures cannot cause a storm.
    /// </summary>
    internal async Task RecoverFromRiskControlAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = Now;

            // Some endpoints (popular/series/one) answer -352 to an unsigned or badly signed request that carries no
            // buvid3 cookie, so a jar that lost it is repaired even while the re-bootstrap is cooling down.
            if (_identity is { } current && string.IsNullOrEmpty(GetCookie("buvid3")))
            {
                Log("Risk-control recovery: the device cookies were missing and are applied again");
                ApplyIdentityCookies(current, now);
            }

            if (now - _lastRecovery < _options.RiskControlRecoveryCooldown)
            {
                Log("Risk-control re-bootstrap skipped (cooldown active)");
                return;
            }

            _lastRecovery = now;
            Log("Risk-control re-bootstrap: renewing b_lsid, bili_ticket and WBI key");
            SetCookie("b_lsid", DeviceIdGenerator.CreateLsid(now), expires: null);
            _ticketRetryAfter = default;
            _wbiRetryAfter = default;
            await PrepareAsync(forceTokens: true, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log($"Risk-control re-bootstrap failed: {ex.Message}");
        }
        finally
        {
            _gate.Release();
        }
    }

    internal void Log(string message) => _options.Log?.Invoke(message);

    private bool IsReady(DateTimeOffset now)
    {
        var identity = Volatile.Read(ref _identity);
        return identity is not null
            && _cookiesApplied
            && _mixinKey is not null
            && (!WbiKeysStale(identity, now) || now < _wbiRetryAfter)
            && (!TicketNeedsRefresh(identity, now) || now < _ticketRetryAfter);
    }

    private async Task PrepareAsync(bool forceTokens, CancellationToken cancellationToken)
    {
        var now = Now;
        var dirty = false;

        if (_identity is null)
        {
            var stored = await _store.LoadAsync(cancellationToken).ConfigureAwait(false);
            if (stored is not null && !string.IsNullOrEmpty(stored.Buvid3))
            {
                _identity = stored;
                Log("Loaded persisted device identity");
            }
            else
            {
                _identity = await CreateIdentityAsync(cancellationToken).ConfigureAwait(false);
                dirty = true;
            }
        }

        var identity = _identity;
        if (!_cookiesApplied)
        {
            ApplyIdentityCookies(identity, now);
            _cookiesApplied = true;
        }

        var keysRefreshed = false;
        if (forceTokens || (TicketNeedsRefresh(identity, now) && now >= _ticketRetryAfter))
        {
            try
            {
                identity = await FetchTicketAsync(identity, cancellationToken).ConfigureAwait(false);
                keysRefreshed = identity.WbiKeysFetchedAt >= now;
                _ticketRetryAfter = default;
                dirty = true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // bili_ticket is optional; keep working without it and retry later.
                _ticketRetryAfter = now + TokenRetryDelay;
                Log($"bili_ticket refresh failed, retrying after {TokenRetryDelay.TotalMinutes:0} min: {ex.Message}");
            }
        }

        if (!keysRefreshed && (forceTokens || WbiKeysStale(identity, now)))
        {
            try
            {
                identity = await FetchWbiKeysAsync(identity, cancellationToken).ConfigureAwait(false);
                _wbiRetryAfter = default;
                dirty = true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException && identity.WbiImgKey is not null && identity.WbiSubKey is not null)
            {
                // Yesterday's key usually keeps working for a while; a hard failure surfaces as -352 and recovers then.
                _wbiRetryAfter = now + TokenRetryDelay;
                Log($"WBI key refresh failed, keeping the cached key: {ex.Message}");
            }
        }

        _mixinKey = WbiSigner.GetMixinKey(identity.WbiImgKey!, identity.WbiSubKey!);
        ApplyTicketCookies(identity);
        Volatile.Write(ref _identity, identity);

        if (dirty)
        {
            try
            {
                await _store.SaveAsync(identity, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log($"Saving device identity failed: {ex.Message}");
            }
        }
    }

    private async Task<DeviceIdentity> CreateIdentityAsync(CancellationToken cancellationToken)
    {
        var response = await BiliHttp.SendAsync(
            _http, HttpMethod.Get, BiliEndpoints.FingerSpi, BiliJsonContext.Default.BiliResponseSpiData, false, cancellationToken)
            .ConfigureAwait(false);
        var data = response.Data!;
        if (string.IsNullOrEmpty(data.Buvid3))
        {
            throw new BiliApiException(BiliErrorCodes.InvalidResponse, "finger/spi returned no buvid3", BiliHttp.GetEndpoint(BiliEndpoints.FingerSpi));
        }

        var now = Now;
        Log("Created new device identity via finger/spi");
        return new DeviceIdentity
        {
            Buvid3 = data.Buvid3,
            Buvid4 = data.Buvid4,
            BNut = now.ToUnixTimeSeconds(),
            Uuid = DeviceIdGenerator.CreateUuid(now),
            BuvidFp = DeviceIdGenerator.CreateFingerprint(),
            WebGlRenderer = DmImgParameters.CommonRenderers[Random.Shared.Next(DmImgParameters.CommonRenderers.Length)],
            CreatedAt = now,
        };
    }

    private async Task<DeviceIdentity> FetchTicketAsync(DeviceIdentity identity, CancellationToken cancellationToken)
    {
        var now = Now;
        var ts = now.ToUnixTimeSeconds();
        var query = new QueryParameters()
            .Add("key_id", WebTicketSigner.KeyId)
            .Add("hexsign", WebTicketSigner.Sign(ts))
            .Add("context[ts]", ts)
            .Add("csrf", CsrfToken ?? string.Empty);

        var response = await BiliHttp.SendAsync(
            _http, HttpMethod.Post, BiliEndpoints.GenWebTicket + "?" + query, BiliJsonContext.Default.BiliResponseWebTicketData, false, cancellationToken)
            .ConfigureAwait(false);
        var data = response.Data!;
        if (string.IsNullOrEmpty(data.Ticket))
        {
            throw new BiliApiException(BiliErrorCodes.InvalidResponse, "GenWebTicket returned no ticket", BiliHttp.GetEndpoint(BiliEndpoints.GenWebTicket));
        }

        var createdAt = data.CreatedAt > 0 ? data.CreatedAt : ts;
        var ttl = data.Ttl > 0 ? data.Ttl : 259_200;
        var updated = identity with { BiliTicket = data.Ticket, BiliTicketExpires = createdAt + ttl };

        var img = WbiSigner.ExtractKeyFromUrl(data.Nav?.Img);
        var sub = WbiSigner.ExtractKeyFromUrl(data.Nav?.Sub);
        if (img is not null && sub is not null)
        {
            updated = updated with { WbiImgKey = img, WbiSubKey = sub, WbiKeysFetchedAt = now };
        }

        Log($"bili_ticket renewed, expires {DateTimeOffset.FromUnixTimeSeconds(updated.BiliTicketExpires):u}");
        return updated;
    }

    private async Task<DeviceIdentity> FetchWbiKeysAsync(DeviceIdentity identity, CancellationToken cancellationToken)
    {
        // nav answers -101 for anonymous users but still carries wbi_img.
        var response = await BiliHttp.SendAsync(
            _http, HttpMethod.Get, BiliEndpoints.Nav, BiliJsonContext.Default.BiliResponseNavData, true, cancellationToken)
            .ConfigureAwait(false);
        var img = WbiSigner.ExtractKeyFromUrl(response.Data!.WbiImg?.ImgUrl);
        var sub = WbiSigner.ExtractKeyFromUrl(response.Data.WbiImg?.SubUrl);
        if (img is null || sub is null)
        {
            throw new BiliApiException(BiliErrorCodes.InvalidResponse, "nav returned no wbi_img", BiliHttp.GetEndpoint(BiliEndpoints.Nav));
        }

        Log("WBI key refreshed from nav");
        return identity with { WbiImgKey = img, WbiSubKey = sub, WbiKeysFetchedAt = Now };
    }

    private bool TicketNeedsRefresh(DeviceIdentity identity, DateTimeOffset now) =>
        string.IsNullOrEmpty(identity.BiliTicket) ||
        DateTimeOffset.FromUnixTimeSeconds(identity.BiliTicketExpires) - now < _options.TicketRefreshMargin;

    /// <summary>The key rotates daily; refresh once the China-local calendar day changes or after 24 hours.</summary>
    private static bool WbiKeysStale(DeviceIdentity identity, DateTimeOffset now) =>
        string.IsNullOrEmpty(identity.WbiImgKey) ||
        string.IsNullOrEmpty(identity.WbiSubKey) ||
        now - identity.WbiKeysFetchedAt > TimeSpan.FromHours(24) ||
        now.ToOffset(ChinaOffset).Date != identity.WbiKeysFetchedAt.ToOffset(ChinaOffset).Date;

    private void ApplyIdentityCookies(DeviceIdentity identity, DateTimeOffset now)
    {
        var expires = now.AddYears(1);
        SetCookie("buvid3", identity.Buvid3, expires);
        if (!string.IsNullOrEmpty(identity.Buvid4))
        {
            SetCookie("buvid4", identity.Buvid4, expires);
        }

        SetCookie("b_nut", identity.BNut.ToString(CultureInfo.InvariantCulture), expires);
        SetCookie("_uuid", identity.Uuid, expires);
        SetCookie("buvid_fp", identity.BuvidFp, expires);
        SetCookie("b_lsid", DeviceIdGenerator.CreateLsid(now), expires: null);
    }

    private void ApplyTicketCookies(DeviceIdentity identity)
    {
        if (string.IsNullOrEmpty(identity.BiliTicket))
        {
            return;
        }

        var expires = DateTimeOffset.FromUnixTimeSeconds(identity.BiliTicketExpires);
        SetCookie("bili_ticket", identity.BiliTicket, expires);
        SetCookie("bili_ticket_expires", identity.BiliTicketExpires.ToString(CultureInfo.InvariantCulture), expires);
    }

    private void SetCookie(string name, string value, DateTimeOffset? expires)
    {
        var cookie = new Cookie(name, value, "/", CookieDomain) { Secure = false, HttpOnly = false };
        if (expires is { } e)
        {
            cookie.Expires = e.UtcDateTime;
        }

        Cookies.Add(cookie);
    }

    private void ExpireCookies(IEnumerable<string> names)
    {
        // Adding an already-expired cookie removes the stored cookie with the same name/domain/path.
        foreach (var name in names)
        {
            Cookies.Add(new Cookie(name, string.Empty, "/", CookieDomain) { Expired = true });
        }
    }
}
