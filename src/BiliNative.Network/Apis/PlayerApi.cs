using System.Globalization;
using BiliNative.Network.Internal;
using BiliNative.Network.Internal.Json;
using BiliNative.Network.Models;
using BiliNative.Network.Session;

namespace BiliNative.Network.Apis;

/// <summary>Web player stream URLs.</summary>
public sealed class PlayerApi
{
    private readonly BiliTransport _transport;
    private readonly TimeProvider _time;

    internal PlayerApi(BiliTransport transport, TimeProvider time)
    {
        _transport = transport;
        _time = time;
    }

    /// <summary>
    /// Requests stream URLs from <c>/x/player/wbi/playurl</c> (WBI signed, with the dm_img fingerprint the gateway
    /// requires). Stream URLs need the bilibili Referer and expire at <see cref="PlayUrlInfo.ExpiresAt"/>.
    /// </summary>
    public async Task<PlayUrlInfo> GetPlayUrlAsync(PlayUrlRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Bvid) && request.Aid is not > 0)
        {
            throw new ArgumentException("Either Bvid or Aid is required.", nameof(request));
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.Cid);

        var query = new QueryParameters();
        if (!string.IsNullOrWhiteSpace(request.Bvid))
        {
            query.Add("bvid", request.Bvid);
        }
        else
        {
            query.Add("avid", request.Aid!.Value);
        }

        query.Add("cid", request.Cid)
            .Add("qn", request.Quality)
            .Add("fnver", 0)
            .Add("fnval", (int)request.Format)
            .Add("fourk", request.AllowFourK ? 1 : 0)
            .Add("gaia_source", string.Empty)
            .Add("from_client", "BROWSER")
            .Add("is_main_page", true)
            .Add("need_fragment", false)
            .Add("isGaiaAvoided", false)
            .Add("voice_balance", 1)
            .Add("web_location", WebLocations.VideoPage);
        if (request.TryLook)
        {
            query.Add("try_look", 1);
        }

        var data = await _transport.GetDataAsync(
            new BiliRequest
            {
                Url = BiliEndpoints.PlayUrl,
                Query = query,
                SignWbi = true,
                IncludeDmImg = true,
                ConfigureQuery = AddPlaySession,
            },
            BiliJsonContext.Default.BiliResponsePlayUrlData,
            cancellationToken).ConfigureAwait(false);

        return Map(data);
    }

    /// <summary>
    /// Player information of a part (<c>/x/player/wbi/v2</c>, WBI signed); anonymous requests get the danmaku mask
    /// and the chapters too. Only the fields <see cref="PlayerInfo"/> describes are read.
    /// </summary>
    public async Task<PlayerInfo> GetPlayerInfoAsync(long aid, long cid, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(aid);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cid);

        var data = await _transport.GetDataAsync(
            new BiliRequest
            {
                Url = BiliEndpoints.PlayerInfo,
                Query = new QueryParameters().Add("aid", aid).Add("cid", cid).Add("web_location", WebLocations.VideoPage),
                SignWbi = true,
            },
            BiliJsonContext.Default.BiliResponsePlayerInfoData,
            cancellationToken).ConfigureAwait(false);

        var mask = data.DmMask is { Fps: > 0, MaskUrl: { Length: > 0 } url } dto && ToAbsolute(url) is { } absolute
            ? new DanmakuMaskSource(dto.Cid > 0 ? dto.Cid : cid, dto.Fps, absolute)
            : null;
        var chapters = VideoChapter.Normalize((data.ViewPoints ?? []).Select(p => new VideoChapter(
            p.From, p.To, p.Content?.Trim() ?? string.Empty, p.ImageUrl is { Length: > 0 } image ? ToAbsolute(image) : null)));
        return new PlayerInfo { DanmakuMask = mask, Chapters = chapters };
    }

    /// <summary>Mask URLs come protocol-relative; chapter pictures with or without a scheme.</summary>
    private static string? ToAbsolute(string url)
    {
        var absolute = url.StartsWith("//", StringComparison.Ordinal) ? "https:" + url : url;
        return Uri.TryCreate(absolute, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" ? uri.AbsoluteUri : null;
    }

    private void AddPlaySession(QueryParameters query, BiliSession session) =>
        query.Add("session", DeviceIdGenerator.CreatePlaySession(session.RequiredIdentity.Buvid3, _time.GetUtcNow()));

    /// <summary>Maps a play URL payload; PGC answers carry the same payload under <c>video_info</c>.</summary>
    internal static PlayUrlInfo Map(PlayUrlData data)
    {
        var formats = (data.SupportFormats ?? []).ToDictionary(f => f.Quality, f => f);
        var qualities = new List<QualityOption>();
        var accept = data.AcceptQuality ?? [];
        for (var i = 0; i < accept.Count; i++)
        {
            var quality = accept[i];
            formats.TryGetValue(quality, out var format);
            var description = data.AcceptDescription is { } d && i < d.Count ? d[i] : format?.NewDescription ?? quality.ToString(CultureInfo.InvariantCulture);
            qualities.Add(new QualityOption(quality, description, format?.DisplayDesc, format?.Codecs ?? []));
        }

        var dash = data.Dash;
        var videos = (dash?.Video ?? []).Select(ToStream).OfType<DashStream>().ToList();
        var audios = (dash?.Audio ?? []).Select(ToStream).OfType<DashStream>().ToList();
        var dolby = (dash?.Dolby?.Audio ?? []).Select(ToStream).OfType<DashStream>().ToList();
        var flac = dash?.Flac?.Audio is { } f ? ToStream(f) : null;
        var segments = (data.Durl ?? [])
            .Where(s => !string.IsNullOrEmpty(s.Url))
            .Select(s => new ProgressiveSegment(s.Order, s.Url!, s.BackupUrl ?? [], s.Size, s.Length))
            .ToList();

        var info = new PlayUrlInfo
        {
            Quality = data.Quality,
            Format = data.Format ?? string.Empty,
            TimeLengthMilliseconds = data.TimeLength,
            VideoCodecId = data.VideoCodecId,
            AcceptQualities = qualities,
            IsDash = dash is not null,
            DashDurationSeconds = dash?.Duration ?? 0,
            MinBufferTimeSeconds = dash?.MinBufferTime ?? 0,
            Videos = videos,
            Audios = audios,
            DolbyType = dash?.Dolby?.Type ?? 0,
            DolbyAudios = dolby,
            FlacAudio = flac,
            FlacDisplay = dash?.Flac?.Display ?? false,
            ProgressiveSegments = segments,
            LastPlayTimeMilliseconds = data.LastPlayTime,
            LastPlayCid = data.LastPlayCid,
            Loudness = ToLoudness(data.Volume),
        };
        return info with { ExpiresAt = GetEarliestDeadline(info.AllStreamUrls) };
    }

    private static LoudnessInfo? ToLoudness(VolumeDto? dto)
    {
        if (dto is null || ParseDouble(dto.MeasuredI) is not { } integrated)
        {
            return null;
        }

        var scenes = dto.MultiSceneArgs;
        return new LoudnessInfo
        {
            MeasuredIntegrated = integrated,
            MeasuredTruePeak = ParseDouble(dto.MeasuredTp),
            MeasuredRange = ParseDouble(dto.MeasuredLra),
            MeasuredThreshold = ParseDouble(dto.MeasuredThreshold),
            TargetIntegrated = ParseDouble(dto.TargetI),
            TargetTruePeak = ParseDouble(dto.TargetTp),
            NormalTargetIntegrated = ParseDouble(scenes?.NormalTargetI),
            HighDynamicTargetIntegrated = ParseDouble(scenes?.HighDynamicTargetI),
            UndersizedTargetIntegrated = ParseDouble(scenes?.UndersizedTargetI),
        };
    }

    private static double? ParseDouble(string? value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : null;

    private static DashStream? ToStream(DashStreamDto dto)
    {
        var baseUrl = dto.BaseUrlCamel ?? dto.BaseUrlSnake;
        if (string.IsNullOrEmpty(baseUrl))
        {
            return null;
        }

        return new DashStream
        {
            Id = dto.Id,
            BaseUrl = baseUrl,
            BackupUrls = dto.BackupUrlCamel ?? dto.BackupUrlSnake ?? [],
            Bandwidth = dto.Bandwidth,
            MimeType = dto.MimeTypeCamel ?? dto.MimeTypeSnake ?? string.Empty,
            Codecs = dto.Codecs ?? string.Empty,
            CodecId = dto.CodecId,
            Width = dto.Width,
            Height = dto.Height,
            FrameRate = dto.FrameRateCamel ?? dto.FrameRateSnake ?? string.Empty,
            Sar = string.IsNullOrEmpty(dto.Sar) ? null : dto.Sar,
            StartWithSap = dto.StartWithSap,
            Initialization = ByteRange.Parse(dto.SegmentBase?.Initialization ?? dto.SegmentBaseCamel?.Initialization),
            IndexRange = ByteRange.Parse(dto.SegmentBase?.IndexRange ?? dto.SegmentBaseCamel?.IndexRange),
        };
    }

    private static DateTimeOffset? GetEarliestDeadline(IEnumerable<string> urls)
    {
        long? earliest = null;
        foreach (var raw in urls)
        {
            if (Uri.TryCreate(raw, UriKind.Absolute, out var url) &&
                long.TryParse(UrlQuery.GetValue(url, "deadline"), NumberStyles.None, CultureInfo.InvariantCulture, out var deadline) &&
                deadline > 0 &&
                (earliest is null || deadline < earliest))
            {
                earliest = deadline;
            }
        }

        return earliest is { } value ? DateTimeOffset.FromUnixTimeSeconds(value) : null;
    }
}
