using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using BiliNative.Download.Internal;
using BiliNative.Media;
using BiliNative.Network;
using BiliNative.Network.Cdn;
using BiliNative.Network.Models;
using Microsoft.Win32.SafeHandles;

namespace BiliNative.Download;

public sealed partial class DownloadManager
{
    private const int MaxParallelBlocks = 4;
    private const int MaxBlockAttempts = 8;
    private const int MaxPlayUrlAttempts = 3;
    private const int MaxRefreshesPerTransfer = 6;
    private const int Mp3Bitrate = 320_000;

    /// <summary>A rejected URL re-resolves the play URL unless the last refresh is younger than this.</summary>
    private static readonly TimeSpan MinRefreshInterval = TimeSpan.FromSeconds(5);

    /// <summary>The play URL is re-resolved before a block request when its deadline is closer than this.</summary>
    private static readonly TimeSpan ExpiryMargin = TimeSpan.FromMinutes(2);

    private static readonly TimeSpan CoverTimeout = TimeSpan.FromSeconds(15);

    private async Task RunJobAsync(JobEntry entry, RunContext run)
    {
        try
        {
            await ExecuteAsync(entry, run).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (run.Token.IsCancellationRequested)
        {
            Log($"job {entry.Id} stopped");
        }
        catch (DownloadFailure failure)
        {
            Log($"job {entry.Id} failed: {failure.Message} ({Describe(failure.InnerException)})");
            TrySetState(entry, run, DownloadState.Error, failure.Message);
        }
        catch (Exception ex)
        {
            var message = ex is IOException or UnauthorizedAccessException ? DownloadFailure.FromIo(ex).Message : FailureMessages.Network;
            Log($"job {entry.Id} failed: {message} ({Describe(ex)})");
            TrySetState(entry, run, DownloadState.Error, message);
        }
        finally
        {
            lock (_lock)
            {
                if (entry.Run == run)
                {
                    entry.Run = null;
                }

                PumpLocked();
            }
        }
    }

    private async Task ExecuteAsync(JobEntry entry, RunContext run)
    {
        var token = run.Token;
        List<StreamState> streams;
        lock (_lock)
        {
            streams = [.. entry.Streams];
        }

        if (streams.Count == 0)
        {
            RemoveTempDirectory(entry);
        }

        // A finished transfer whose export failed or was interrupted goes straight to the export.
        if (streams.Count == 0 || !streams.All(s => s.IsComplete && FileHasLength(Path.Combine(entry.TempDirectory, s.FileName), s.Size)))
        {
            for (var round = 0; ; round++)
            {
                var routes = await ResolveRoutesAsync(entry, run, reconcile: true, token).ConfigureAwait(false);
                using var holder = new RouteHolder(routes, ct => ResolveRoutesAsync(entry, run, reconcile: false, ct));
                lock (_lock)
                {
                    run.Routes = holder;
                }

                try
                {
                    await TransferAsync(entry, run, holder, token).ConfigureAwait(false);
                    break;
                }
                catch (TransferRestartException ex) when (round < 3)
                {
                    Log($"job {entry.Id}: {ex.Message}; resolving the streams again");
                }
                finally
                {
                    lock (_lock)
                    {
                        run.Routes = null;
                    }
                }
            }
        }

        await ExportAsync(entry, run, token).ConfigureAwait(false);
    }

    /// <summary>
    /// Requests the play URL and picks the job's streams. With <paramref name="reconcile"/> the persisted streams are
    /// kept when the response still offers the same identity and replaced otherwise; without it (a refresh during a
    /// transfer) a missing identity restarts the transfer.
    /// </summary>
    private async Task<MediaRoutes> ResolveRoutesAsync(JobEntry entry, RunContext run, bool reconcile, CancellationToken token)
    {
        var request = entry.Request;
        var playUrl = await FetchPlayUrlAsync(request, token).ConfigureAwait(false);
        List<StreamState> existing;
        lock (_lock)
        {
            existing = [.. entry.Streams];
        }

        SelectedStream? Keep(StreamRole role) =>
            existing.FirstOrDefault(s => s.Role == role) is { } state ? StreamSelector.FindSame(playUrl, state) : null;

        var selected = new List<SelectedStream>();
        if (request.Kind == DownloadKind.Video)
        {
            if (playUrl.Videos.Count > 0)
            {
                selected.Add(Keep(StreamRole.Video) ?? StreamSelector.ChooseVideo(playUrl, request.Quality)!);
                if ((Keep(StreamRole.Audio) ?? StreamSelector.ChooseAudio(playUrl)) is { } audio)
                {
                    selected.Add(audio);
                }
            }
            else if (StreamSelector.ProgressiveAsStream(playUrl) is { } progressive)
            {
                selected.Add(Keep(StreamRole.Progressive) ?? new SelectedStream(StreamRole.Progressive, progressive.Id, 0, progressive));
            }
            else
            {
                throw new DownloadFailure(FailureMessages.Unsupported);
            }
        }
        else
        {
            selected.Add(Keep(StreamRole.Audio) ?? StreamSelector.ChooseAudio(playUrl) ?? throw new DownloadFailure(FailureMessages.NoAudio));
        }

        var unchanged = selected.Count == existing.Count && selected.All(s => existing.Any(s.Matches));
        if (!unchanged)
        {
            if (!reconcile)
            {
                throw new TransferRestartException("the stream being downloaded is no longer offered");
            }

            lock (_lock)
            {
                if (entry.Run == run)
                {
                    entry.Streams = selected.Select(s => existing.FirstOrDefault(s.Matches) ?? new StreamState { Role = s.Role, StreamId = s.StreamId, CodecId = s.CodecId }).ToList();
                    entry.ActualQuality = request.Kind == DownloadKind.Video ? selected[0].StreamId : 0;
                    EmitLocked(entry);
                    MarkDirtyLocked(immediate: true);
                }
            }

            if (existing.Count > 0)
            {
                Log($"job {entry.Id}: stream identity changed; restarting the replaced streams");
            }
        }

        if (reconcile)
        {
            Log($"job {entry.Id}: {DescribeSelection(selected)}");
        }

        var primary = selected[0];
        var secondary = selected.Count > 1 ? selected[1] : null;
        CdnPlaybackSession? session = null;
        try
        {
            session = await _cdn.PrepareAsync(primary.Source, secondary?.Source, playUrl, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            Log($"job {entry.Id}: node selection failed ({ex.GetType().Name}); using the issued URLs");
        }

        var routes = new MediaRoutes(playUrl, primary, secondary, session);
        Log($"job {entry.Id}: node {routes.Host}{(session is null ? string.Empty : $" ({session.Decision})")}, URLs expire {playUrl.ExpiresAt?.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture) ?? "-"}");
        return routes;
    }

    private async Task<PlayUrlInfo> FetchPlayUrlAsync(DownloadRequest request, CancellationToken token)
    {
        var playRequest = new PlayUrlRequest
        {
            Bvid = string.IsNullOrWhiteSpace(request.Bvid) ? null : request.Bvid,
            Aid = string.IsNullOrWhiteSpace(request.Bvid) ? request.Aid : null,
            Cid = request.Cid,
            Quality = request.Kind == DownloadKind.Video ? request.Quality : VideoQuality.P1080,
            Format = PlayUrlFormat.AllDash,
            TryLook = !_client.Session.IsAuthenticated,
        };

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await _client.Player.GetPlayUrlAsync(playRequest, token).ConfigureAwait(false);
            }
            catch (BiliApiException ex)
            {
                Log($"playurl attempt {attempt} failed: code {ex.Code}");
                if (attempt >= MaxPlayUrlAttempts)
                {
                    throw new DownloadFailure(FailureMessages.PlayUrl, ex);
                }
            }
            catch (Exception ex) when (!token.IsCancellationRequested && ex is HttpRequestException or OperationCanceledException or IOException)
            {
                Log($"playurl attempt {attempt} failed: {Describe(ex)}");
                if (attempt >= MaxPlayUrlAttempts)
                {
                    throw new DownloadFailure(FailureMessages.Network, ex);
                }
            }

            await Task.Delay(TimeSpan.FromSeconds(2 * attempt), token).ConfigureAwait(false);
        }
    }

    private async Task TransferAsync(JobEntry entry, RunContext run, RouteHolder holder, CancellationToken token)
    {
        List<StreamState> streams;
        lock (_lock)
        {
            streams = [.. entry.Streams];
        }

        EnsureTempDirectory(entry);
        var files = new ConcurrentDictionary<StreamRole, SafeFileHandle>();
        var headers = _cdn.PlayerHeaders;
        var clock = Stopwatch.StartNew();
        long fetched = 0;
        long resumed;
        lock (_lock)
        {
            resumed = streams.Sum(s => s.DoneBytes);
        }

        try
        {
            foreach (var stream in streams.Where(s => s.Size > 0))
            {
                var path = Path.Combine(entry.TempDirectory, stream.FileName);
                if (!FileHasLength(path, stream.Size))
                {
                    lock (_lock)
                    {
                        if (stream.DoneBytes > 0)
                        {
                            Log($"job {entry.Id}: {stream.FileName} is missing or truncated; downloading it again");
                        }

                        stream.Reset(stream.Size);
                        resumed = streams.Sum(s => s.DoneBytes);
                    }
                }

                files[stream.Role] = OpenStreamFile(path, stream.Size);
            }

            (SafeFileHandle, long) OpenTarget(StreamState stream, int block, long total)
            {
                var created = false;
                lock (_lock)
                {
                    if (stream.Size == 0)
                    {
                        stream.Reset(total);
                        created = true;
                        MarkDirtyLocked(immediate: false);
                    }
                    else if (stream.Size != total)
                    {
                        throw new StreamSizeChangedException(stream.Role, stream.Size, total);
                    }
                }

                var file = created
                    ? files.GetOrAdd(stream.Role, _ => OpenStreamFile(Path.Combine(entry.TempDirectory, stream.FileName), total))
                    : files[stream.Role];
                return (file, stream.BlockLength(block));
            }

            async Task FetchBlockAsync(StreamState stream, int block, CancellationToken ct)
            {
                Exception? last = null;
                for (var attempt = 1; attempt <= MaxBlockAttempts; attempt++)
                {
                    var routes = holder.Current;
                    if (routes.PlayUrl.ExpiresAt is { } expires && expires - DateTimeOffset.UtcNow < ExpiryMargin && holder.RefreshCount < MaxRefreshesPerTransfer)
                    {
                        Log($"job {entry.Id}: stream URLs expire at {expires.ToLocalTime():HH:mm:ss}; resolving again");
                        await holder.RefreshAsync(routes, ct).ConfigureAwait(false);
                        routes = holder.Current;
                    }

                    var (url, version) = routes.Get(stream.Role);
                    long counted = 0;
                    var start = stream.Size > 0 ? stream.BlockStart(block) : 0;
                    var end = start + (stream.Size > 0 ? stream.BlockLength(block) : StreamState.DefaultBlockSize) - 1;
                    try
                    {
                        await _http!.FetchAsync(
                            url,
                            start,
                            end,
                            headers,
                            total => OpenTarget(stream, block, total),
                            n =>
                            {
                                counted += n;
                                entry.AddInFlight(n);
                                entry.ProgressDirty = true;
                            },
                            ct).ConfigureAwait(false);
                        lock (_lock)
                        {
                            entry.AddInFlight(-counted);
                            stream.MarkDone(block);
                            entry.ProgressDirty = true;
                            MarkDirtyLocked(immediate: false);
                        }

                        Interlocked.Add(ref fetched, counted);
                        return;
                    }
                    catch (StreamSizeChangedException ex)
                    {
                        entry.AddInFlight(-counted);
                        lock (_lock)
                        {
                            stream.Reset(0);
                            MarkDirtyLocked(immediate: true);
                        }

                        throw new TransferRestartException(ex.Message);
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested && IsTransient(ex))
                    {
                        entry.AddInFlight(-counted);
                        last = ex;
                        Log($"job {entry.Id}: {stream.Role} block {block} attempt {attempt} on {MediaRoutes.HostOf(url)} failed: {Describe(ex)}");
                        if (attempt == MaxBlockAttempts)
                        {
                            break;
                        }

                        var canRefresh = holder.RefreshCount < MaxRefreshesPerTransfer && DateTimeOffset.UtcNow - holder.LastRefreshAt >= MinRefreshInterval;
                        if (ex is MediaHttpException { UrlRejected: true } && canRefresh)
                        {
                            Log($"job {entry.Id}: URL rejected; resolving the play URL again");
                            await holder.RefreshAsync(routes, ct).ConfigureAwait(false);
                        }
                        else if (!routes.Rotate(version) && canRefresh)
                        {
                            Log($"job {entry.Id}: every node failed; resolving the play URL again");
                            await holder.RefreshAsync(routes, ct).ConfigureAwait(false);
                        }
                        else if (!ReferenceEquals(routes, holder.Current) || routes.Get(stream.Role).Version != version)
                        {
                            Log($"job {entry.Id}: retrying on {holder.Current.Host}");
                        }

                        await Task.Delay(Backoff(attempt), ct).ConfigureAwait(false);
                    }
                    catch
                    {
                        entry.AddInFlight(-counted);
                        throw;
                    }
                }

                throw new DownloadFailure(FailureMessages.Network, last);
            }

            // Streams of unknown size fetch their first block alone: its Content-Range sizes the temp file.
            var unknown = streams.Where(s => s.Size == 0).ToList();
            await Task.WhenAll(unknown.Select(s => FetchBlockAsync(s, 0, token))).ConfigureAwait(false);
            TrySetState(entry, run, DownloadState.Downloading);

            List<(StreamState Stream, int Block)> pending;
            lock (_lock)
            {
                pending = streams.SelectMany(s => Enumerable.Range(0, s.BlockCount).Where(b => !s.IsDone(b)).Select(b => (s, b))).ToList();
            }

            await Parallel.ForEachAsync(
                pending,
                new ParallelOptions { MaxDegreeOfParallelism = MaxParallelBlocks, CancellationToken = token },
                async (item, ct) => await FetchBlockAsync(item.Stream, item.Block, ct).ConfigureAwait(false)).ConfigureAwait(false);
        }
        finally
        {
            foreach (var file in files.Values)
            {
                file.Dispose();
            }
        }

        clock.Stop();
        long total;
        lock (_lock)
        {
            total = streams.Sum(s => s.Size);
            MarkDirtyLocked(immediate: true);
        }

        var seconds = Math.Max(clock.Elapsed.TotalSeconds, 0.001);
        Log($"job {entry.Id}: transfer complete, fetched {fetched:N0} of {total:N0} bytes ({resumed:N0} resumed) in {seconds:F1} s, {fetched / seconds / 1_000_000:F2} MB/s via {_http!.Kind}, {holder.RefreshCount} play URL refreshes");
        TransferStatsHook?.Invoke(new TransferStats(entry.Id, fetched, total, resumed, clock.Elapsed, _http.Kind));
    }

    private async Task ExportAsync(JobEntry entry, RunContext run, CancellationToken token)
    {
        List<StreamState> streams;
        lock (_lock)
        {
            streams = [.. entry.Streams];
        }

        var request = entry.Request;
        var temp = entry.TempDirectory;
        string Temp(StreamRole role) => Path.Combine(temp, streams.First(s => s.Role == role).FileName);
        TransferCompletedHook?.Invoke(entry.Id, streams.Select(s => Path.Combine(temp, s.FileName)).ToList());

        string produced;
        string extension;
        if (streams.Any(s => s.Role == StreamRole.Progressive))
        {
            produced = Temp(StreamRole.Progressive);
            extension = ".mp4";
        }
        else
        {
            var tags = await BuildTagsAsync(request, token).ConfigureAwait(false);
            try
            {
                if (request.Kind == DownloadKind.Video)
                {
                    produced = Path.Combine(temp, "export.mp4");
                    extension = ".mp4";
                    var inputs = streams.OrderBy(s => s.Role).Select(s => Path.Combine(temp, s.FileName)).ToList();
                    await Mp4Remuxer.RemuxAsync(inputs, produced, Mp4Brand.Video, tags, null, token).ConfigureAwait(false);
                }
                else
                {
                    var m4a = Path.Combine(temp, "export.m4a");
                    await Mp4Remuxer.RemuxAsync([Temp(StreamRole.Audio)], m4a, Mp4Brand.Audio, tags, null, token).ConfigureAwait(false);
                    if (entry.AudioFormat == AudioExportFormat.Mp3)
                    {
                        produced = Path.Combine(temp, "export.mp3");
                        extension = ".mp3";
                        await AudioTranscoder.ToMp3Async(m4a, produced, tags, Mp3Bitrate, null, token).ConfigureAwait(false);
                        File.Delete(m4a);
                    }
                    else
                    {
                        produced = m4a;
                        extension = ".m4a";
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (DownloadFailure.IsDiskFull(ex))
            {
                throw new DownloadFailure(FailureMessages.DiskFull, ex);
            }
            catch (Exception ex)
            {
                throw new DownloadFailure(FailureMessages.Transcode, ex);
            }
        }

        long total;
        lock (_lock)
        {
            token.ThrowIfCancellationRequested();
            run.Committing = true;
            total = streams.Sum(s => s.Size);
        }

        string final;
        try
        {
            final = OutputPaths.MoveToUnique(produced, OutputPaths.Build(entry.OutputDirectory, request, extension));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw DownloadFailure.FromIo(ex);
        }

        lock (_lock)
        {
            entry.OutputPath = final;
            entry.FinishedBytes = total;
            entry.CompletedAt = DateTimeOffset.Now;
            entry.Streams = [];
            entry.State = DownloadState.Completed;
            entry.Error = null;
            if (_jobs.Contains(entry))
            {
                EmitLocked(entry);
                MarkDirtyLocked(immediate: true);
            }
        }

        RemoveTempDirectory(entry);
        Log($"job {entry.Id} completed: {Path.GetFileName(final)}");
    }

    private async Task<MediaTags> BuildTagsAsync(DownloadRequest request, CancellationToken token)
    {
        var multiPart = request.PartCount > 1;
        return new MediaTags
        {
            Title = multiPart && !string.IsNullOrWhiteSpace(request.PartTitle) ? request.PartTitle : request.Title,
            Album = multiPart ? request.Title : null,
            Artist = request.OwnerName,
            Comment = $"https://www.bilibili.com/video/{request.Bvid}?p={request.Page.ToString(CultureInfo.InvariantCulture)}",
            Cover = await FetchCoverAsync(request.CoverUrl, token).ConfigureAwait(false),
        };
    }

    private async Task<byte[]?> FetchCoverAsync(string? coverUrl, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(coverUrl))
        {
            return null;
        }

        var url = coverUrl.StartsWith("//", StringComparison.Ordinal) ? "https:" + coverUrl
            : coverUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? "https://" + coverUrl["http://".Length..]
            : coverUrl;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(CoverTimeout);
        try
        {
            return await _client.Http.GetByteArrayAsync(url, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            Log($"cover download failed ({Describe(ex)}); exporting without cover");
            return null;
        }
    }

    private void EnsureTempDirectory(JobEntry entry)
    {
        try
        {
            var root = Path.Combine(entry.OutputDirectory, TempFolderName);
            var info = Directory.CreateDirectory(root);
            if (!info.Attributes.HasFlag(FileAttributes.Hidden))
            {
                info.Attributes |= FileAttributes.Hidden;
            }

            Directory.CreateDirectory(entry.TempDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw DownloadFailure.FromIo(ex);
        }
    }

    private void RemoveTempDirectory(JobEntry entry)
    {
        try
        {
            if (Directory.Exists(entry.TempDirectory))
            {
                Directory.Delete(entry.TempDirectory, recursive: true);
            }

            var root = Path.Combine(entry.OutputDirectory, TempFolderName);
            if (Directory.Exists(root) && !Directory.EnumerateFileSystemEntries(root).Any())
            {
                Directory.Delete(root);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"job {entry.Id}: removing temp files failed ({ex.GetType().Name})");
        }
    }

    private static SafeFileHandle OpenStreamFile(string path, long size)
    {
        try
        {
            var exists = File.Exists(path);
            var handle = File.OpenHandle(
                path,
                exists ? FileMode.Open : FileMode.CreateNew,
                FileAccess.ReadWrite,
                FileShare.Read,
                FileOptions.Asynchronous,
                exists ? 0 : size);
            try
            {
                if (RandomAccess.GetLength(handle) != size)
                {
                    RandomAccess.SetLength(handle, size);
                }
            }
            catch
            {
                handle.Dispose();
                throw;
            }

            return handle;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw DownloadFailure.FromIo(ex);
        }
    }

    private static bool FileHasLength(string path, long size)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists && info.Length == size;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsTransient(Exception ex) =>
        ex is MediaHttpException or TimeoutException or HttpRequestException or OperationCanceledException or IOException;

    private static TimeSpan Backoff(int attempt) =>
        TimeSpan.FromMilliseconds(Math.Min(500 * Math.Pow(2, attempt - 1), 10_000));

    private static string DescribeSelection(IEnumerable<SelectedStream> selected) =>
        string.Join(", ", selected.Select(s => s.Role switch
        {
            StreamRole.Video => $"video qn {s.StreamId} codec {s.CodecId} {s.Source.Width}x{s.Source.Height} {s.Source.Bandwidth / 1000} kbps",
            StreamRole.Audio => $"audio {s.StreamId} {s.Source.Bandwidth / 1000} kbps",
            _ => $"progressive qn {s.StreamId}",
        }));

    private static string Describe(Exception? ex) => ex switch
    {
        null => "-",
        MediaHttpException http => http.Message,
        HttpRequestException { HttpRequestError: var error } => $"{nameof(HttpRequestException)} {error}",
        _ => $"{ex.GetType().Name}: {ex.Message}",
    };
}
