using System.Net;
using BiliNative.Network.Apis;
using BiliNative.Network.Internal;
using BiliNative.Network.Session;

namespace BiliNative.Network;

/// <summary>
/// Entry point of the bilibili web API layer. Create one instance per app and keep it for the app's lifetime:
/// it owns the pooled HTTP/2 connection handler, the shared cookie jar and the device session.
/// </summary>
public sealed class BiliClient : IDisposable
{
    private const string WebOrigin = "https://www.bilibili.com";
    private const int CookiesPerDomain = 200;

    /// <param name="options">Tunables; defaults are used when null.</param>
    /// <param name="identityStore">Device identity persistence; defaults to <see cref="JsonFileDeviceIdentityStore"/>.</param>
    public BiliClient(BiliClientOptions? options = null, IDeviceIdentityStore? identityStore = null)
    {
        Options = options ?? new BiliClientOptions();
        // The default of 20 cookies per domain evicts the oldest ones first, which are the device identity cookies.
        var cookies = new CookieContainer { PerDomainCapacity = CookiesPerDomain };

        // TLS validation stays at the platform default; no certificate callback is installed.
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            UseCookies = true,
            CookieContainer = cookies,
            ConnectTimeout = Options.ConnectTimeout,
            PooledConnectionLifetime = Options.PooledConnectionLifetime,
            PooledConnectionIdleTimeout = Options.PooledConnectionIdleTimeout,
            EnableMultipleHttp2Connections = true,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5,
        };

        Http = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = Options.RequestTimeout,
            DefaultRequestVersion = HttpVersion.Version20,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
        };

        var headers = Http.DefaultRequestHeaders;
        headers.TryAddWithoutValidation("User-Agent", Options.UserAgent);
        headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
        headers.TryAddWithoutValidation("Accept-Language", Options.AcceptLanguage);
        headers.Referrer = new Uri(WebOrigin + "/");
        headers.TryAddWithoutValidation("Origin", WebOrigin);

        Session = new BiliSession(Http, cookies, identityStore ?? new JsonFileDeviceIdentityStore(), Options);
        var transport = new BiliTransport(Http, Session, Options);
        Home = new HomeFeedApi(transport);
        Popular = new PopularApi(transport);
        Pgc = new PgcApi(transport);
        Live = new LiveApi(transport);
        Video = new VideoApi(transport);
        Player = new PlayerApi(transport, Options.TimeProvider);
        Search = new SearchApi(transport);
        Comments = new CommentApi(transport);
        Danmaku = new DanmakuApi(transport, Http);
        Account = new AccountApi(transport, Session);
        Library = new LibraryApi(transport);
        Interaction = new InteractionApi(transport);
        Space = new SpaceApi(transport);
        Dynamic = new DynamicApi(transport);
    }

    public BiliClientOptions Options { get; }

    /// <summary>
    /// The configured client (Chrome UA, bilibili Referer/Origin, shared cookies). Reuse it for images or media
    /// probes that need the same headers; do not dispose it separately.
    /// </summary>
    public HttpClient Http { get; }

    public BiliSession Session { get; }

    public AccountApi Account { get; }

    public LibraryApi Library { get; }

    public InteractionApi Interaction { get; }

    public DynamicApi Dynamic { get; }

    public HomeFeedApi Home { get; }

    public PopularApi Popular { get; }

    public PgcApi Pgc { get; }

    public LiveApi Live { get; }

    public VideoApi Video { get; }

    public PlayerApi Player { get; }

    public SearchApi Search { get; }

    public SpaceApi Space { get; }

    public CommentApi Comments { get; }

    public DanmakuApi Danmaku { get; }

    public void Dispose() => Http.Dispose();
}
