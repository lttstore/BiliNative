using System.Buffers;
using System.Globalization;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using BiliNative.Network.Models;

namespace BiliNative.Network.Live;

/// <summary>State of a <see cref="LiveMessageClient"/>.</summary>
public enum LiveConnectionState
{
    /// <summary>Fetching the token or opening and authenticating a connection.</summary>
    Connecting,

    /// <summary>Authenticated; messages flow.</summary>
    Connected,

    /// <summary>The connection was lost or refused; waiting before the next attempt.</summary>
    Reconnecting,

    /// <summary><see cref="LiveMessageClient.RunAsync"/> returned.</summary>
    Stopped,
}

/// <summary>Tunables of a <see cref="LiveMessageClient"/>.</summary>
public sealed class LiveMessageClientOptions
{
    /// <summary>
    /// Account id sent in the authentication packet. Null uses the logged-in account of the session (its
    /// DedeUserID cookie) or 0 when anonymous. Anonymous connections receive masked user names and no user ids.
    /// </summary>
    public long? Uid { get; set; }

    /// <summary>Interval of heartbeats; the server drops connections that stay silent for about 70 seconds.</summary>
    public TimeSpan HeartbeatInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The connection is considered dead when nothing arrives for this long.</summary>
    public TimeSpan ReceiveTimeout { get; set; } = TimeSpan.FromSeconds(70);

    /// <summary>Time allowed for the authentication reply.</summary>
    public TimeSpan AuthTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>First delay before reconnecting; doubled after each failure up to <see cref="MaxReconnectDelay"/>.</summary>
    public TimeSpan MinReconnectDelay { get; set; } = TimeSpan.FromSeconds(1);

    public TimeSpan MaxReconnectDelay { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Body encoding requested from the server: 3 brotli (the web client's choice) or 2 zlib.</summary>
    public LiveProtocolVersion ProtocolVersion { get; set; } = LiveProtocolVersion.Brotli;

    /// <summary>Optional diagnostic sink (connect, auth, reconnect). Never receives the token.</summary>
    public Action<string>? Log { get; set; }
}

/// <summary>
/// Client of a room's message stream (弹幕 / 礼物 / 互动 notifications). <see cref="RunAsync"/> fetches the token
/// and servers, connects over WSS, authenticates, sends heartbeats and reconnects with a fresh token and backoff
/// until cancelled. Events are raised on the receive loop; marshal to the UI thread in the handler.
/// Receiving only: sending danmaku goes through the HTTP API.
/// </summary>
public sealed class LiveMessageClient
{
    private const string Origin = "https://live.bilibili.com";
    private const string HeartbeatBody = "[object Object]";

    private readonly BiliClient _client;
    private readonly LiveMessageClientOptions _options;

    public LiveMessageClient(BiliClient client, long roomId, LiveMessageClientOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(roomId);
        _client = client;
        RoomId = roomId;
        _options = options ?? new LiveMessageClientOptions();
    }

    /// <summary>Long room id.</summary>
    public long RoomId { get; }

    public LiveConnectionState State { get; private set; } = LiveConnectionState.Stopped;

    /// <summary>Raised for every <see cref="LiveOperation.Message"/> packet.</summary>
    public event Action<LiveMessage>? MessageReceived;

    /// <summary>Raised for every heartbeat reply with the room popularity it carries.</summary>
    public event Action<long>? PopularityReceived;

    /// <summary>Raised when <see cref="State"/> changes; the text says why for <see cref="LiveConnectionState.Reconnecting"/>.</summary>
    public event Action<LiveConnectionState, string?>? StateChanged;

    /// <summary>Raised when a message packet cannot be parsed; the stream continues.</summary>
    public event Action<Exception>? MessageError;

    /// <summary>Connects and keeps the connection alive until <paramref name="cancellationToken"/> is cancelled.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var delay = _options.MinReconnectDelay;
        var hostIndex = 0;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                SetState(LiveConnectionState.Connecting, null);
                string reason;
                var authenticated = false;
                try
                {
                    var info = await _client.Live.GetDanmakuServerInfoAsync(RoomId, cancellationToken).ConfigureAwait(false);
                    if (info.Hosts.Count == 0)
                    {
                        throw new InvalidOperationException("getDanmuInfo listed no server.");
                    }

                    var host = info.Hosts[hostIndex % info.Hosts.Count];
                    authenticated = await RunConnectionAsync(host, info.Token, () => delay = _options.MinReconnectDelay, cancellationToken).ConfigureAwait(false);
                    reason = "connection closed by the server";
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex) when (ex is WebSocketException or HttpRequestException or BiliApiException or IOException or
                                               InvalidOperationException or FormatException or TimeoutException or JsonException)
                {
                    reason = $"{ex.GetType().Name}: {ex.Message}";
                }

                // A server that refuses the connection is skipped next time; one that served messages is kept.
                if (!authenticated)
                {
                    hostIndex++;
                }

                SetState(LiveConnectionState.Reconnecting, reason);
                Log($"room {RoomId}: {reason}; reconnecting in {delay.TotalSeconds:0.#} s");
                await Task.Delay(delay, _client.Options.TimeProvider, cancellationToken).ConfigureAwait(false);
                delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, _options.MaxReconnectDelay.Ticks));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            SetState(LiveConnectionState.Stopped, null);
        }
    }

    /// <returns>True when the connection was authenticated before it ended.</returns>
    private async Task<bool> RunConnectionAsync(LiveDanmakuHost host, string token, Action onAuthenticated, CancellationToken cancellationToken)
    {
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("User-Agent", _client.Options.UserAgent);
        socket.Options.SetRequestHeader("Origin", Origin);
        socket.Options.Cookies = _client.Session.Cookies;
        socket.Options.KeepAliveInterval = Timeout.InfiniteTimeSpan;

        using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        connectTimeout.CancelAfter(_client.Options.ConnectTimeout + _options.AuthTimeout);
        await socket.ConnectAsync(host.WebSocketUri, connectTimeout.Token).ConfigureAwait(false);
        Log($"room {RoomId}: connected to {host.Host}");

        using var sendGate = new SemaphoreSlim(1, 1);
        await SendAsync(socket, sendGate, LivePacketCodec.Encode(LiveOperation.Auth, BuildAuthBody(token)), connectTimeout.Token).ConfigureAwait(false);

        var buffer = new ArrayBufferWriter<byte>(16 * 1024);
        var authenticated = false;
        using var connection = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task? heartbeat = null;
        try
        {
            while (true)
            {
                var timeout = authenticated ? _options.ReceiveTimeout : _options.AuthTimeout;
                if (!await ReceiveMessageAsync(socket, buffer, timeout, connection.Token).ConfigureAwait(false))
                {
                    return authenticated;
                }

                foreach (var packet in LivePacketCodec.Decode(buffer.WrittenSpan))
                {
                    switch (packet.Operation)
                    {
                        case LiveOperation.AuthReply:
                            var code = ReadAuthCode(packet.Body);
                            if (code != 0)
                            {
                                throw new InvalidOperationException($"Authentication rejected with code {code}.");
                            }
                            authenticated = true;
                            onAuthenticated();
                            SetState(LiveConnectionState.Connected, null);
                            heartbeat = RunHeartbeatAsync(socket, sendGate, connection.Token);
                            break;
                        case LiveOperation.HeartbeatReply when packet.Popularity is { } popularity:
                            PopularityReceived?.Invoke(popularity);
                            break;
                        case LiveOperation.Message:
                            Dispatch(packet.Body);
                            break;
                    }
                }

                if (!authenticated)
                {
                    throw new InvalidOperationException("The first answer was not an authentication reply.");
                }
            }
        }
        finally
        {
            await connection.CancelAsync().ConfigureAwait(false);
            if (heartbeat is not null)
            {
                try
                {
                    await heartbeat.ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or ObjectDisposedException)
                {
                }
            }
            if (socket.State == WebSocketState.Open)
            {
                using var close = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, close.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is OperationCanceledException or WebSocketException)
                {
                }
            }
        }
    }

    private async Task RunHeartbeatAsync(ClientWebSocket socket, SemaphoreSlim gate, CancellationToken cancellationToken)
    {
        var packet = LivePacketCodec.Encode(LiveOperation.Heartbeat, HeartbeatBody);
        while (!cancellationToken.IsCancellationRequested)
        {
            await SendAsync(socket, gate, packet, cancellationToken).ConfigureAwait(false);
            await Task.Delay(_options.HeartbeatInterval, _client.Options.TimeProvider, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task SendAsync(ClientWebSocket socket, SemaphoreSlim gate, byte[] packet, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await socket.SendAsync(packet, WebSocketMessageType.Binary, endOfMessage: true, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Reads one whole WebSocket message into <paramref name="buffer"/>; false when the server closed.</summary>
    private static async Task<bool> ReceiveMessageAsync(ClientWebSocket socket, ArrayBufferWriter<byte> buffer, TimeSpan timeout, CancellationToken cancellationToken)
    {
        buffer.ResetWrittenCount();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        while (true)
        {
            ValueWebSocketReceiveResult result;
            try
            {
                result = await socket.ReceiveAsync(buffer.GetMemory(8 * 1024), deadline.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"Nothing received for {timeout.TotalSeconds:0} s.");
            }

            if (result.MessageType == WebSocketMessageType.Close)
            {
                return false;
            }

            buffer.Advance(result.Count);
            if (result.EndOfMessage)
            {
                return true;
            }
        }
    }

    private void Dispatch(byte[] body)
    {
        LiveMessage message;
        try
        {
            message = LiveMessageParser.Parse(body);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException)
        {
            MessageError?.Invoke(ex);
            return;
        }
        MessageReceived?.Invoke(message);
    }

    private string BuildAuthBody(string token)
    {
        var uid = _options.Uid ?? (long.TryParse(_client.Session.GetCookie("DedeUserID"), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("uid", uid);
            writer.WriteNumber("roomid", RoomId);
            writer.WriteNumber("protover", (int)_options.ProtocolVersion);
            writer.WriteString("buvid", _client.Session.Identity?.Buvid3 ?? string.Empty);
            writer.WriteString("platform", "web");
            writer.WriteNumber("type", 2);
            writer.WriteString("key", token);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static int ReadAuthCode(byte[] body)
    {
        using var document = JsonDocument.Parse(body);
        return document.RootElement.TryGetProperty("code", out var code) && code.TryGetInt32(out var value) ? value : -1;
    }

    private void SetState(LiveConnectionState state, string? reason)
    {
        if (State == state && reason is null)
        {
            return;
        }
        State = state;
        StateChanged?.Invoke(state, reason);
    }

    private void Log(string message) => _options.Log?.Invoke(message);
}
