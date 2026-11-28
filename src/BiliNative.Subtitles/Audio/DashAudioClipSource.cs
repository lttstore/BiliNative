using System.Buffers.Binary;
using System.Net;
using BiliNative.Media;
using BiliNative.Subtitles.Recognition;
using BiliNative.Subtitles.Services;

namespace BiliNative.Subtitles.Audio;

/// <summary>An audio clip cut from a longer stream, with the media time it starts at.</summary>
public sealed record TimedClip(AudioClip Clip, double Start);

/// <summary>Supplies audio excerpts of the media being played.</summary>
public interface IAudioClipSource
{
    /// <summary>
    /// Returns audio covering at least [<paramref name="start"/>, <paramref name="end"/>) where the media has it; the
    /// clip may begin earlier and end later, on the stream's own segment boundaries.
    /// </summary>
    Task<TimedClip?> GetClipAsync(double start, double end, CancellationToken cancellationToken);
}

/// <summary>A DASH audio representation with a SegmentBase index: its URLs (first preferred) and byte ranges.</summary>
/// <param name="Initialization">Inclusive range of the <c>ftyp</c> + <c>moov</c> boxes.</param>
/// <param name="Index">Inclusive range of the <c>sidx</c> box.</param>
public sealed record DashAudioStream(IReadOnlyList<string> Urls, (long Start, long End) Initialization, (long Start, long End) Index);

/// <summary>
/// Cuts clips from a DASH audio stream with HTTP range requests: reads the init segment and the segment index once,
/// then fetches the subsegments that cover a time span, rebases their decode times to zero and remuxes them into a
/// progressive M4A, a container every transcription service accepts. Samples are copied, never re-encoded.
/// </summary>
public sealed class DashAudioClipSource : IAudioClipSource
{
    private const uint Moof = 0x6D6F6F66;
    private const uint Traf = 0x74726166;
    private const uint Tfdt = 0x74666474;

    /// <summary>Largest span fetched at once, guarding against a broken index.</summary>
    private const long MaxClipBytes = 24 * 1024 * 1024;

    private readonly HttpClient _http;
    private readonly DashAudioStream _stream;
    private readonly IReadOnlyList<KeyValuePair<string, string>> _headers;
    private readonly string _workDirectory;
    private readonly SemaphoreSlim _indexLock = new(1, 1);
    private byte[]? _init;
    private IReadOnlyList<SidxReference>? _references;
    private int _preferredUrl;

    /// <param name="headers">Headers the stream host requires (user agent, referer).</param>
    /// <param name="workDirectory">Folder for the short-lived files of the remux.</param>
    public DashAudioClipSource(HttpClient http, DashAudioStream stream, IEnumerable<KeyValuePair<string, string>> headers, string workDirectory)
    {
        if (stream.Urls.Count == 0)
        {
            throw new ArgumentException("The stream has no URL.", nameof(stream));
        }

        _http = http;
        _stream = stream;
        _headers = [.. headers];
        _workDirectory = workDirectory;
    }

    /// <summary>Media duration covered by the index, once it has been read.</summary>
    public double? Duration => _references is { Count: > 0 } references ? references[^1].End : null;

    public async Task<TimedClip?> GetClipAsync(double start, double end, CancellationToken cancellationToken)
    {
        var references = await EnsureIndexAsync(cancellationToken).ConfigureAwait(false);
        var first = -1;
        var last = -1;
        for (var i = 0; i < references.Count; i++)
        {
            if (references[i].End > start && references[i].Start < end)
            {
                if (first < 0)
                {
                    first = i;
                }

                last = i;
            }
        }

        if (first < 0)
        {
            return null;
        }

        var from = references[first].Offset;
        var to = references[last].Offset + references[last].Size - 1;
        if (to - from + 1 > MaxClipBytes)
        {
            throw new SubtitleServiceException(ServiceErrorKind.InvalidResponse, "The requested audio span is larger than expected.");
        }

        var fragments = await FetchAsync(from, to, cancellationToken).ConfigureAwait(false);
        var clipStart = references[first].Start;
        var duration = references[last].End - clipStart;
        var data = await RemuxAsync(BuildFragmentedFile(_init!, fragments), cancellationToken).ConfigureAwait(false);
        return new TimedClip(new AudioClip(data, "clip.m4a", "audio/mp4", duration), clipStart);
    }

    private async Task<IReadOnlyList<SidxReference>> EnsureIndexAsync(CancellationToken cancellationToken)
    {
        if (_references is { } ready)
        {
            return ready;
        }

        await _indexLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_references is { } loaded)
            {
                return loaded;
            }

            var (initStart, initEnd) = _stream.Initialization;
            var (indexStart, indexEnd) = _stream.Index;
            byte[] init, index;
            if (indexStart == initEnd + 1)
            {
                var both = await FetchAsync(initStart, indexEnd, cancellationToken).ConfigureAwait(false);
                init = both[..(int)(initEnd - initStart + 1)];
                index = both[(int)(indexStart - initStart)..];
            }
            else
            {
                init = await FetchAsync(initStart, initEnd, cancellationToken).ConfigureAwait(false);
                index = await FetchAsync(indexStart, indexEnd, cancellationToken).ConfigureAwait(false);
            }

            var references = SidxIndex.Parse(index, indexStart);
            if (references.Count == 0)
            {
                throw new SubtitleServiceException(ServiceErrorKind.InvalidResponse, "The segment index lists no subsegments.");
            }

            _init = init;
            _references = references;
            return references;
        }
        finally
        {
            _indexLock.Release();
        }
    }

    /// <summary>Fetches an inclusive byte range, moving to the next URL when one fails.</summary>
    private async Task<byte[]> FetchAsync(long from, long to, CancellationToken cancellationToken)
    {
        SubtitleServiceException? failure = null;
        for (var attempt = 0; attempt < _stream.Urls.Count; attempt++)
        {
            var index = (_preferredUrl + attempt) % _stream.Urls.Count;
            try
            {
                var data = await FetchFromAsync(_stream.Urls[index], from, to, cancellationToken).ConfigureAwait(false);
                _preferredUrl = index;
                return data;
            }
            catch (SubtitleServiceException ex)
            {
                failure = ex;
            }
        }

        throw failure!;
    }

    private async Task<byte[]> FetchFromAsync(string url, long from, long to, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(from, to);
        foreach (var (name, value) in _headers)
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.PartialContent)
            {
                // A 200 would be the whole file: the host ignored the range, so this URL is not usable.
                var kind = (int)response.StatusCode is >= 500 or 429 ? ServiceErrorKind.Server : ServiceErrorKind.BadRequest;
                throw new SubtitleServiceException(kind, $"The audio host answered HTTP {(int)response.StatusCode} to a range request.", (int)response.StatusCode);
            }

            var data = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
            if (data.Length != to - from + 1)
            {
                throw new SubtitleServiceException(ServiceErrorKind.Network, $"The audio host sent {data.Length} of {to - from + 1} bytes.");
            }

            return data;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new SubtitleServiceException(ServiceErrorKind.Timeout, "The audio host did not answer in time.");
        }
        catch (HttpRequestException ex)
        {
            throw new SubtitleServiceException(ServiceErrorKind.Network, "The audio host could not be reached: " + ex.Message, inner: ex);
        }
    }

    /// <summary>
    /// The init segment followed by the fragments, with every <c>tfdt</c> shifted so that the first fragment starts at
    /// time zero; otherwise the remuxed file would open with silence as long as the clip's position in the media.
    /// </summary>
    internal static byte[] BuildFragmentedFile(byte[] init, byte[] fragments)
    {
        var file = new byte[init.Length + fragments.Length];
        init.CopyTo(file, 0);
        fragments.CopyTo(file, init.Length);
        ulong? baseTime = null;
        ForEachBox(file, init.Length, file.Length, Moof, moof =>
            ForEachBox(file, moof.ContentStart, moof.End, Traf, traf =>
                ForEachBox(file, traf.ContentStart, traf.End, Tfdt, tfdt =>
                {
                    var span = file.AsSpan(tfdt.ContentStart, tfdt.End - tfdt.ContentStart);
                    var version = span[0];
                    var value = version == 1 ? BinaryPrimitives.ReadUInt64BigEndian(span[4..]) : BinaryPrimitives.ReadUInt32BigEndian(span[4..]);
                    baseTime ??= value;
                    var rebased = value >= baseTime ? value - baseTime.Value : 0;
                    if (version == 1)
                    {
                        BinaryPrimitives.WriteUInt64BigEndian(span[4..], rebased);
                    }
                    else
                    {
                        BinaryPrimitives.WriteUInt32BigEndian(span[4..], (uint)rebased);
                    }
                })));
        return file;
    }

    private readonly record struct Box(int ContentStart, int End);

    private static void ForEachBox(byte[] buffer, int start, int end, uint type, Action<Box> visit)
    {
        var position = start;
        while (end - position >= 8)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(position));
            var boxType = BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(position + 4));
            var header = 8;
            if (size == 1 && end - position >= 16)
            {
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(buffer.AsSpan(position + 8));
                header = 16;
            }
            else if (size == 0)
            {
                size = end - position;
            }

            if (size < header || size > end - position)
            {
                throw new SubtitleServiceException(ServiceErrorKind.InvalidResponse, "The audio fragments are malformed.");
            }

            if (boxType == type)
            {
                visit(new Box(position + header, position + (int)size));
            }

            position += (int)size;
        }
    }

    private async Task<byte[]> RemuxAsync(byte[] fragmented, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_workDirectory);
        var name = Guid.NewGuid().ToString("N");
        var input = Path.Combine(_workDirectory, name + ".m4s");
        var output = Path.Combine(_workDirectory, name + ".m4a");
        try
        {
            await File.WriteAllBytesAsync(input, fragmented, cancellationToken).ConfigureAwait(false);
            await Mp4Remuxer.RemuxAsync([input], output, Mp4Brand.Audio, cancellationToken: cancellationToken).ConfigureAwait(false);
            return await File.ReadAllBytesAsync(output, cancellationToken).ConfigureAwait(false);
        }
        catch (MediaFormatException ex)
        {
            throw new SubtitleServiceException(ServiceErrorKind.InvalidResponse, "The audio stream could not be remuxed: " + ex.Message, inner: ex);
        }
        finally
        {
            TryDelete(input);
            TryDelete(output);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
