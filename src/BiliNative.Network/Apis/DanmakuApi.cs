using System.Net;
using System.Net.Http.Headers;
using BiliNative.Network.Internal;
using BiliNative.Network.Internal.Json;
using BiliNative.Network.Models;

namespace BiliNative.Network.Apis;

/// <summary>Video danmaku (segmented protobuf API).</summary>
public sealed class DanmakuApi
{
    /// <summary>Each segment covers this much of the part's timeline.</summary>
    public static readonly TimeSpan SegmentLength = TimeSpan.FromMinutes(6);

    /// <summary>Danmaku type of a video (as opposed to 2 = comic).</summary>
    private const int VideoType = 1;

    private readonly BiliTransport _transport;
    private readonly HttpClient _http;

    internal DanmakuApi(BiliTransport transport, HttpClient http)
    {
        _transport = transport;
        _http = http;
    }

    /// <summary>Number of segments of a part lasting <paramref name="durationSeconds"/> (at least 1).</summary>
    public static int GetSegmentCount(double durationSeconds) =>
        Math.Max(1, (int)Math.Ceiling(durationSeconds / SegmentLength.TotalSeconds));

    /// <summary>1-based index of the segment that contains <paramref name="positionSeconds"/>.</summary>
    public static int GetSegmentIndex(double positionSeconds) =>
        Math.Max(0, (int)(positionSeconds / SegmentLength.TotalSeconds)) + 1;

    /// <summary>
    /// One 6-minute segment of a part's danmaku (<c>/x/v2/dm/wbi/web/seg.so</c>, <c>DmSegMobileReply</c>). Only regular
    /// (modes 1-7) and code (mode 8) danmaku are returned. Anonymous requests may receive a reduced set. A segment past
    /// the end of the part is empty.
    /// </summary>
    /// <param name="cid">Part id (the danmaku <c>oid</c>).</param>
    /// <param name="segmentIndex">1-based segment index.</param>
    /// <param name="aid">Video id (<c>pid</c>); optional.</param>
    public async Task<IReadOnlyList<DanmakuItem>> GetSegmentAsync(
        long cid,
        int segmentIndex,
        long? aid = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cid);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(segmentIndex);

        var query = new QueryParameters().Add("type", VideoType).Add("oid", cid);
        if (aid is > 0)
        {
            query.Add("pid", aid.Value);
        }

        query.Add("segment_index", segmentIndex).Add("web_location", WebLocations.VideoPage);

        var body = await _transport.GetBytesAsync(
            new BiliRequest { Url = BiliEndpoints.DanmakuSegment, Query = query, SignWbi = true },
            cancellationToken).ConfigureAwait(false);

        try
        {
            return ParseSegment(body);
        }
        catch (FormatException ex)
        {
            throw new BiliApiException(BiliErrorCodes.InvalidResponse, "Malformed danmaku segment", BiliHttp.GetEndpoint(BiliEndpoints.DanmakuSegment), innerException: ex);
        }
    }

    /// <summary>
    /// Sends a danmaku to a video part (<c>/x/v2/dm/post</c>) as the logged-in account. Fails with the server's
    /// code and message when the danmaku is refused (send interval, account level, forbidden content, ...).
    /// </summary>
    /// <param name="cid">Part id (the danmaku <c>oid</c>).</param>
    /// <param name="progressMilliseconds">Position in the part at which the danmaku appears.</param>
    /// <param name="color">RGB888 color.</param>
    /// <param name="fontSize">18 small or 25 standard.</param>
    /// <param name="mode">Scroll, Top or Bottom.</param>
    public async Task<PostedDanmaku> PostAsync(
        long cid,
        long aid,
        string text,
        int progressMilliseconds,
        int color,
        int fontSize,
        DanmakuMode mode,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cid);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(aid);
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if (mode is not (DanmakuMode.Scroll or DanmakuMode.Top or DanmakuMode.Bottom))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        var data = await _transport.GetDataAsync(
            new BiliRequest
            {
                Url = BiliEndpoints.DanmakuPost,
                Method = HttpMethod.Post,
                Query = new QueryParameters().Add("web_location", WebLocations.VideoPage),
                Form = new QueryParameters()
                    .Add("type", VideoType)
                    .Add("oid", cid)
                    .Add("msg", text)
                    .Add("aid", aid)
                    .Add("progress", Math.Max(0, progressMilliseconds))
                    .Add("color", color & 0xFFFFFF)
                    .Add("fontsize", fontSize)
                    .Add("pool", (int)DanmakuPool.Normal)
                    .Add("mode", (int)mode)
                    // Microsecond timestamp; with it the server's send interval is 5 s instead of 90 s.
                    .Add("rnd", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000),
                CsrfField = "csrf",
                SignWbi = true,
            },
            BiliJsonContext.Default.BiliResponseDanmakuPostData,
            cancellationToken).ConfigureAwait(false);
        return new PostedDanmaku(data.Dmid, data.Visible);
    }

    /// <summary>Reads the segment table of a danmaku mask (<see cref="PlayerApi.GetPlayerInfoAsync"/>) with two range requests.</summary>
    public async Task<DanmakuMaskIndex> GetMaskIndexAsync(DanmakuMaskSource source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        var (header, fileLength) = await GetRangeAsync(source.Url, 0, WebMaskFormat.HeaderLength, cancellationToken).ConfigureAwait(false);
        try
        {
            var count = WebMaskFormat.ReadSegmentCount(header);
            var (table, _) = count == 0
                ? ([], fileLength)
                : await GetRangeAsync(source.Url, WebMaskFormat.HeaderLength, count * WebMaskFormat.TableEntryLength, cancellationToken).ConfigureAwait(false);
            return new DanmakuMaskIndex(source, WebMaskFormat.ReadSegments(table, count, fileLength), fileLength);
        }
        catch (FormatException ex)
        {
            throw new BiliApiException(BiliErrorCodes.InvalidResponse, ex.Message, BiliHttp.GetEndpoint(source.Url), innerException: ex);
        }
    }

    /// <summary>
    /// The frames of <paramref name="count"/> consecutive mask segments from <paramref name="firstSegment"/> on,
    /// fetched with one range request, ordered by time.
    /// </summary>
    public async Task<IReadOnlyList<DanmakuMaskFrame>> GetMaskFramesAsync(
        DanmakuMaskIndex index, int firstSegment, int count, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentOutOfRangeException.ThrowIfNegative(firstSegment);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(firstSegment + count, index.Segments.Count, nameof(count));

        var first = index.Segments[firstSegment];
        var last = index.Segments[firstSegment + count - 1];
        var (body, _) = await GetRangeAsync(
            index.Source.Url, first.Offset, last.Offset + last.Length - first.Offset, cancellationToken).ConfigureAwait(false);
        try
        {
            var frames = new List<DanmakuMaskFrame>();
            for (var i = firstSegment; i < firstSegment + count; i++)
            {
                var segment = index.Segments[i];
                frames.AddRange(WebMaskFormat.ReadFrames(body.AsSpan((int)(segment.Offset - first.Offset), (int)segment.Length)));
            }
            return frames;
        }
        catch (FormatException ex)
        {
            throw new BiliApiException(BiliErrorCodes.InvalidResponse, ex.Message, BiliHttp.GetEndpoint(index.Source.Url), innerException: ex);
        }
    }

    /// <summary>Bytes <paramref name="offset"/>..+<paramref name="length"/> of a file, and the file's length.</summary>
    private async Task<(byte[] Body, long FileLength)> GetRangeAsync(string url, long offset, long length, CancellationToken cancellationToken)
    {
        var endpoint = BiliHttp.GetEndpoint(url);
        using var request = new HttpRequestMessage(HttpMethod.Get, url)
        {
            Version = _http.DefaultRequestVersion,
            VersionPolicy = _http.DefaultVersionPolicy,
        };
        request.Headers.Range = new RangeHeaderValue(offset, offset + length - 1);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new BiliApiException(-(int)response.StatusCode, response.ReasonPhrase, endpoint, response.StatusCode);
        }
        var body = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        long fileLength;
        if (response.StatusCode == HttpStatusCode.PartialContent)
        {
            fileLength = response.Content.Headers.ContentRange?.Length ?? offset + body.Length;
        }
        else
        {
            // The server ignored the range and sent the whole file.
            fileLength = body.Length;
            body = offset + length <= body.Length ? body.AsSpan((int)offset, (int)length).ToArray() : [];
        }
        if (body.Length != length)
        {
            throw new BiliApiException(BiliErrorCodes.InvalidResponse, "Truncated danmaku mask", endpoint, response.StatusCode);
        }
        return (body, fileLength);
    }

    /// <summary>Parses a <c>DmSegMobileReply</c> message; only <c>elems</c> (field 1) is read.</summary>
    internal static List<DanmakuItem> ParseSegment(ReadOnlySpan<byte> data)
    {
        var items = new List<DanmakuItem>();
        var reader = new ProtobufReader(data);
        while (!reader.IsEnd)
        {
            var (field, type) = reader.ReadTag();
            if (field == 1 && type == WireType.LengthDelimited)
            {
                items.Add(ParseElem(reader.ReadBytes()));
            }
            else
            {
                reader.Skip(type);
            }
        }

        return items;
    }

    private static DanmakuItem ParseElem(ReadOnlySpan<byte> data)
    {
        long id = 0;
        long ctime = 0;
        int progress = 0, mode = 1, fontSize = 25, color = 0xFFFFFF, weight = 0, pool = 0, attr = 0;
        string midHash = string.Empty, content = string.Empty;

        var reader = new ProtobufReader(data);
        while (!reader.IsEnd)
        {
            var (field, type) = reader.ReadTag();
            switch (field)
            {
                case 1 when type == WireType.Varint:
                    id = reader.ReadInt64();
                    break;
                case 2 when type == WireType.Varint:
                    progress = reader.ReadInt32();
                    break;
                case 3 when type == WireType.Varint:
                    mode = reader.ReadInt32();
                    break;
                case 4 when type == WireType.Varint:
                    fontSize = reader.ReadInt32();
                    break;
                case 5 when type == WireType.Varint:
                    color = (int)((uint)reader.ReadVarint() & 0xFFFFFF);
                    break;
                case 6 when type == WireType.LengthDelimited:
                    midHash = reader.ReadString();
                    break;
                case 7 when type == WireType.LengthDelimited:
                    content = reader.ReadString();
                    break;
                case 8 when type == WireType.Varint:
                    ctime = reader.ReadInt64();
                    break;
                case 9 when type == WireType.Varint:
                    weight = reader.ReadInt32();
                    break;
                case 11 when type == WireType.Varint:
                    pool = reader.ReadInt32();
                    break;
                case 13 when type == WireType.Varint:
                    attr = reader.ReadInt32();
                    break;
                default:
                    reader.Skip(type);
                    break;
            }
        }

        return new DanmakuItem
        {
            Id = id,
            ProgressMilliseconds = Math.Max(0, progress),
            Mode = mode is 2 or 3 ? DanmakuMode.Scroll : (DanmakuMode)mode,
            FontSize = fontSize > 0 ? fontSize : 25,
            Color = color,
            MidHash = midHash,
            Content = content,
            PostedAt = Mapping.FromUnix(ctime),
            Weight = weight,
            Pool = (DanmakuPool)pool,
            Attributes = attr,
        };
    }
}
