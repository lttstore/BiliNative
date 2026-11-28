using BiliNative.Network.Internal;
using BiliNative.Network.Internal.Json;
using BiliNative.Network.Media;
using BiliNative.Network.Models;
using BiliNative.Network.Session;

namespace BiliNative.Network.Apis;

/// <summary>QR-code login, the logged-in account's profile, and its watch-later list.</summary>
public sealed class AccountApi
{
    private const int QrNotScanned = 86101;
    private const int QrScanned = 86090;
    private const int QrExpired = 86038;

    private readonly BiliTransport _transport;
    private readonly BiliSession _session;

    internal AccountApi(BiliTransport transport, BiliSession session)
    {
        _transport = transport;
        _session = session;
    }

    /// <summary>Starts a QR-code login attempt.</summary>
    public async Task<LoginQrCode> CreateLoginQrCodeAsync(CancellationToken cancellationToken = default)
    {
        var data = await _transport.GetDataAsync(
            new BiliRequest { Url = BiliEndpoints.LoginQrGenerate, Query = new QueryParameters().Add("source", "main-fe-header") },
            BiliJsonContext.Default.BiliResponseLoginQrGenerateData,
            cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(data.Url) || string.IsNullOrEmpty(data.QrcodeKey))
        {
            throw new BiliApiException(BiliErrorCodes.InvalidResponse, "qrcode/generate returned no code", BiliHttp.GetEndpoint(BiliEndpoints.LoginQrGenerate));
        }
        return new LoginQrCode(data.Url, data.QrcodeKey);
    }

    /// <summary>
    /// Asks whether the code was scanned and confirmed. On <see cref="LoginQrState.Confirmed"/> the response has set
    /// the login cookies on the session, and the session tokens are renewed for the account.
    /// </summary>
    public async Task<LoginQrState> PollLoginQrCodeAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var data = await _transport.GetDataAsync(
            new BiliRequest
            {
                Url = BiliEndpoints.LoginQrPoll,
                Query = new QueryParameters().Add("qrcode_key", key).Add("source", "main-fe-header"),
            },
            BiliJsonContext.Default.BiliResponseLoginQrPollData,
            cancellationToken).ConfigureAwait(false);

        switch (data.Code)
        {
            case 0 when _session.IsAuthenticated:
                await _session.RefreshTokensAsync(cancellationToken).ConfigureAwait(false);
                _session.NotifyAuthenticationChanged();
                return LoginQrState.Confirmed;
            case QrNotScanned:
                return LoginQrState.WaitingForScan;
            case QrScanned:
                return LoginQrState.WaitingForConfirm;
            case QrExpired:
                return LoginQrState.Expired;
            default:
                throw new BiliApiException(data.Code == 0 ? BiliErrorCodes.InvalidResponse : data.Code, data.Message, BiliHttp.GetEndpoint(BiliEndpoints.LoginQrPoll));
        }
    }

    /// <summary>The logged-in account, or null when the session is anonymous or its login has expired.</summary>
    public async Task<AccountProfile?> GetProfileAsync(CancellationToken cancellationToken = default)
    {
        if (!_session.IsAuthenticated)
        {
            return null;
        }
        // nav answers -101 with a payload when the login is no longer valid.
        var response = await _transport.SendAsync(
            new BiliRequest { Url = BiliEndpoints.Nav, AcceptNonZeroCode = true },
            BiliJsonContext.Default.BiliResponseNavData,
            cancellationToken).ConfigureAwait(false);
        if (response.Code != 0 && response.Code != BiliErrorCodes.NotLoggedIn)
        {
            throw new BiliApiException(response.Code, response.Message, BiliHttp.GetEndpoint(BiliEndpoints.Nav));
        }
        var data = response.Data!;
        if (!data.IsLogin)
        {
            return null;
        }
        return new AccountProfile(
            data.Mid,
            data.Uname ?? string.Empty,
            BiliImageUrl.Normalize(data.Face),
            data.LevelInfo?.CurrentLevel ?? 0,
            data.VipStatus == 1,
            data.VipStatus == 1 && data.VipDueDate > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(data.VipDueDate) : null,
            data.Money,
            data.Wallet?.BcoinBalance ?? 0);
    }

    public async Task<AccountStat> GetStatAsync(CancellationToken cancellationToken = default)
    {
        var data = await _transport.GetDataAsync(
            new BiliRequest { Url = BiliEndpoints.NavStat },
            BiliJsonContext.Default.BiliResponseNavStatData,
            cancellationToken).ConfigureAwait(false);
        return new AccountStat(data.Following, data.Follower, data.DynamicCount);
    }

    /// <summary>
    /// Ends the login on the server, then removes the login cookies. When the request fails the cookies stay, so the
    /// session remains logged in and the call can be repeated; a login the server no longer knows counts as ended.
    /// </summary>
    public async Task LogoutAsync(CancellationToken cancellationToken = default)
    {
        if (_session.IsAuthenticated)
        {
            var response = await _transport.SendAsync(
                new BiliRequest { Url = BiliEndpoints.Logout, Method = HttpMethod.Post, CsrfField = "biliCSRF", AcceptNonZeroCode = true },
                BiliJsonContext.Default.StatusResponse,
                cancellationToken).ConfigureAwait(false);
            if (response.Code != 0 && response.Code != BiliErrorCodes.NotLoggedIn)
            {
                throw new BiliApiException(response.Code, response.Message, BiliHttp.GetEndpoint(BiliEndpoints.Logout));
            }
        }
        _session.ClearAuthCookies();
    }

    /// <summary>Adds a video to the watch-later list. Fails with <see cref="BiliErrorCodes.NotLoggedIn"/> when anonymous.</summary>
    public Task AddWatchLaterAsync(long aid, CancellationToken cancellationToken = default)
        => SendWatchLaterAsync(BiliEndpoints.WatchLaterAdd, aid, cancellationToken);

    /// <summary>Removes a video from the watch-later list.</summary>
    public Task RemoveWatchLaterAsync(long aid, CancellationToken cancellationToken = default)
        => SendWatchLaterAsync(BiliEndpoints.WatchLaterDelete, aid, cancellationToken);

    /// <summary>Loads one page (1-based) of the watch-later list, newest first. Fails with <see cref="BiliErrorCodes.NotLoggedIn"/> when anonymous.</summary>
    public async Task<WatchLaterPage> GetWatchLaterAsync(int page, int pageSize = 20, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        var data = await _transport.GetDataAsync(
            new BiliRequest
            {
                Url = BiliEndpoints.WatchLaterList,
                Query = new QueryParameters()
                    .Add("pn", page)
                    .Add("ps", pageSize)
                    .Add("viewed", 0)
                    .Add("key", string.Empty)
                    .Add("asc", false)
                    .Add("need_split", true)
                    .Add("web_location", WebLocations.WatchLater),
            },
            BiliJsonContext.Default.BiliResponseWatchLaterData,
            cancellationToken).ConfigureAwait(false);

        var items = new List<WatchLaterItem>(data.List!.Count);
        foreach (var dto in data.List)
        {
            if (dto.Aid <= 0 || string.IsNullOrEmpty(dto.Bvid))
            {
                continue;
            }
            items.Add(new WatchLaterItem(
                dto.Aid,
                dto.Bvid,
                dto.Cid,
                dto.Title ?? string.Empty,
                BiliImageUrl.Normalize(dto.Pic),
                dto.Duration,
                Mapping.FromUnix(dto.PubDate),
                Mapping.FromUnix(dto.AddAt),
                dto.Progress,
                Mapping.ToOwner(dto.Owner),
                Mapping.ToCardStat(dto.Stat)));
        }
        return new WatchLaterPage(data.Count, items);
    }

    /// <summary>Removes every video that has been watched to the end from the watch-later list.</summary>
    public Task RemoveWatchedWatchLaterAsync(CancellationToken cancellationToken = default)
        => _transport.SendAsync(
            new BiliRequest { Url = BiliEndpoints.WatchLaterDelete, Method = HttpMethod.Post, Form = new QueryParameters().Add("viewed", true), CsrfField = "csrf" },
            BiliJsonContext.Default.StatusResponse,
            cancellationToken);

    /// <summary>Empties the watch-later list.</summary>
    public Task ClearWatchLaterAsync(CancellationToken cancellationToken = default)
        => _transport.SendAsync(
            new BiliRequest { Url = BiliEndpoints.WatchLaterClear, Method = HttpMethod.Post, CsrfField = "csrf" },
            BiliJsonContext.Default.StatusResponse,
            cancellationToken);

    private Task SendWatchLaterAsync(string url, long aid, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(aid);
        return _transport.SendAsync(
            new BiliRequest { Url = url, Method = HttpMethod.Post, Form = new QueryParameters().Add("aid", aid), CsrfField = "csrf" },
            BiliJsonContext.Default.StatusResponse,
            cancellationToken);
    }
}
