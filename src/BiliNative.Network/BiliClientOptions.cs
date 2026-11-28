namespace BiliNative.Network;

/// <summary>
/// Tunables for <see cref="BiliClient"/>. The defaults mirror a current desktop Chrome on Windows.
/// </summary>
public sealed class BiliClientOptions
{
    /// <summary>Desktop Chrome user agent sent with every request.</summary>
    public string UserAgent { get; set; } =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/150.0.0.0 Safari/537.36";

    /// <summary>Value of the Accept-Language header.</summary>
    public string AcceptLanguage { get; set; } = "zh-CN,zh;q=0.9,en;q=0.8";

    /// <summary>Overall timeout of a single API request (headers and body).</summary>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>TCP + TLS connect timeout.</summary>
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Pooled connections are recycled after this long so DNS changes are picked up.</summary>
    public TimeSpan PooledConnectionLifetime { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Idle pooled connections are closed after this long.</summary>
    public TimeSpan PooledConnectionIdleTimeout { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>bili_ticket is renewed once its remaining lifetime drops below this margin (ticket TTL is 3 days).</summary>
    public TimeSpan TicketRefreshMargin { get; set; } = TimeSpan.FromHours(12);

    /// <summary>
    /// Minimum interval between two risk-control (-352 / -412) re-bootstraps. Requests that hit risk control inside
    /// this window still retry once after a backoff, but do not trigger another re-bootstrap.
    /// </summary>
    public TimeSpan RiskControlRecoveryCooldown { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Clock used for signing timestamps and token expiry. Override in tests.</summary>
    public TimeProvider TimeProvider { get; set; } = TimeProvider.System;

    /// <summary>Optional diagnostic sink (bootstrap, token refresh, risk-control recovery). Never receives cookie values.</summary>
    public Action<string>? Log { get; set; }
}
