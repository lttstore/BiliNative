using System.Diagnostics;
using BiliNative.Subtitles.Audio;
using BiliNative.Subtitles.Cache;
using BiliNative.Subtitles.Recognition;
using BiliNative.Subtitles.Services;
using BiliNative.Subtitles.Translation;

namespace BiliNative.Subtitles.Pipeline;

/// <summary>What a <see cref="RecognitionSession"/> works on and how.</summary>
public sealed record RecognitionSessionOptions
{
    /// <summary>Identifies the media for the cache, e.g. its cid.</summary>
    public required string MediaKey { get; init; }

    public required IAudioClipSource Audio { get; init; }

    public required ISpeechRecognizer Recognizer { get; init; }

    /// <summary>Translates the recognised lines when set together with <see cref="TargetLanguage"/>.</summary>
    public ITranslator? Translator { get; init; }

    public TranslationLanguage? TargetLanguage { get; init; }

    public required SubtitleCache Cache { get; init; }

    /// <summary>Media length in seconds when known; no block past it is requested.</summary>
    public double? MediaDuration { get; init; }

    /// <summary>Length of one recognition block.</summary>
    public double BlockSeconds { get; init; } = 60;

    /// <summary>Audio added before and after a block, so that speech across a block boundary is heard whole by one of them.</summary>
    public double OverlapSeconds { get; init; } = 2;

    /// <summary>Blocks after the one being played that are prepared ahead.</summary>
    public int PrefetchBlocks { get; init; } = 2;

    /// <summary>Lines of the previous block given to the translator as context.</summary>
    public int ContextLines { get; init; } = 3;

    public RetryPolicy Retry { get; init; } = new();

    /// <summary>Wait before a block that failed after its retries is tried again.</summary>
    public TimeSpan FailureCooldown { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Diagnostics; messages never contain credentials.</summary>
    public Action<string>? Log { get; init; }
}

/// <summary>Which part of the work a problem belongs to.</summary>
public enum SubtitleStage
{
    Audio,
    Recognition,
    Translation,
}

/// <param name="WillRetry">False when the failure needs a settings change: recognition stops, or translation stops.</param>
public sealed record SubtitleProblem(SubtitleStage Stage, SubtitleServiceException Error, bool WillRetry);

/// <summary>
/// Generates subtitles for one media item while it plays. The timeline is split into fixed blocks; the block at the
/// playback position and the next <see cref="RecognitionSessionOptions.PrefetchBlocks"/> are cut from the audio
/// (with an overlap on both sides), transcribed, translated and cached, one at a time. A seek re-targets the work at
/// the new position and abandons a block that is no longer needed. A cue belongs to the block its midpoint falls in,
/// which merges the overlapping clips without duplicates.
/// </summary>
public sealed class RecognitionSession : IDisposable
{
    private readonly RecognitionSessionOptions _options;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly RequestRateLimiter _recognitionLimit;
    private readonly RequestRateLimiter? _translationLimit;
    private readonly string _setupKey;
    private readonly string? _translationKey;
    private readonly HashSet<int> _done = [];
    private readonly Dictionary<int, long> _failedAt = [];
    private readonly Lock _jobLock = new();
    private ITranslator? _translator;
    private CancellationTokenSource? _job;
    private int _jobBlock = -1;
    private double _position;
    private bool _problemShown;
    private Task? _loop;

    public RecognitionSession(RecognitionSessionOptions options)
    {
        _options = options;
        _recognitionLimit = new RequestRateLimiter(Math.Max(1, options.Recognizer.RequestsPerMinute));
        _setupKey = $"{options.Recognizer.CacheKey}|block={options.BlockSeconds}|overlap={options.OverlapSeconds}";
        if (options.Translator is { } translator && options.TargetLanguage is { } target)
        {
            _translator = translator;
            _translationLimit = new RequestRateLimiter(Math.Max(1, translator.RequestsPerMinute));
            _translationKey = $"{translator.CacheKey}|{target.Code}";
        }
    }

    public SubtitleTrack Track { get; } = new();

    /// <summary>Raised on a worker thread when a block cannot be completed.</summary>
    public event Action<SubtitleProblem>? ProblemOccurred;

    /// <summary>Raised on a worker thread when work succeeds again after a problem.</summary>
    public event Action? Recovered;

    /// <summary>True once recognition stopped for good (a failure that needs a settings change).</summary>
    public bool IsStopped { get; private set; }

    /// <summary>Completes when the session stops.</summary>
    public Task Completion => _loop ?? Task.CompletedTask;

    public void Start(double position)
    {
        Volatile.Write(ref _position, Math.Max(0, position));
        _loop ??= Task.Run(() => RunAsync(_stop.Token));
    }

    /// <summary>Follows playback; call it on every position change and after seeks.</summary>
    public void SetPosition(double seconds)
    {
        var previous = Volatile.Read(ref _position);
        Volatile.Write(ref _position, Math.Max(0, seconds));
        var block = BlockAt(seconds);
        if (block == BlockAt(previous))
        {
            return;
        }

        lock (_jobLock)
        {
            if (_job is not null && (_jobBlock < block || _jobBlock > block + _options.PrefetchBlocks))
            {
                _options.Log?.Invoke($"block {_jobBlock} no longer needed at {seconds:0.0} s");
                _job.Cancel();
            }
        }

        _signal.Release();
    }

    public void Dispose()
    {
        _stop.Cancel();
        _signal.Release();
    }

    internal int BlockAt(double seconds) => Math.Max(0, (int)Math.Floor(seconds / _options.BlockSeconds));

    private async Task RunAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            var block = NextBlock(out var wakeIn);
            if (block < 0)
            {
                try
                {
                    await _signal.WaitAsync(wakeIn, stop).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                continue;
            }

            using var job = CancellationTokenSource.CreateLinkedTokenSource(stop);
            lock (_jobLock)
            {
                _job = job;
                _jobBlock = block;
            }

            try
            {
                await ProcessAsync(block, job.Token).ConfigureAwait(false);
                _done.Add(block);
                _failedAt.Remove(block);
                if (_problemShown)
                {
                    _problemShown = false;
                    Recovered?.Invoke();
                }
            }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested)
            {
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (StageException ex)
            {
                // Audio failures concern the stream, not the settings: they are always tried again later.
                var fatal = !ex.Error.IsTransient && ex.Stage != SubtitleStage.Audio;
                _options.Log?.Invoke($"block {block} {ex.Stage} failed: {ex.Error.Kind} {ex.Error.Message}");
                _problemShown = true;
                if (fatal && ex.Stage == SubtitleStage.Translation)
                {
                    _translator = null;
                    ProblemOccurred?.Invoke(new SubtitleProblem(ex.Stage, ex.Error, WillRetry: false));
                    continue;
                }

                ProblemOccurred?.Invoke(new SubtitleProblem(ex.Stage, ex.Error, WillRetry: !fatal));
                if (fatal)
                {
                    IsStopped = true;
                    return;
                }

                _failedAt[block] = Stopwatch.GetTimestamp();
            }
            finally
            {
                lock (_jobLock)
                {
                    _job = null;
                    _jobBlock = -1;
                }
            }
        }
    }

    /// <summary>The first block from the playback position on that still needs work, or -1 with the time to wait.</summary>
    private int NextBlock(out TimeSpan wakeIn)
    {
        wakeIn = TimeSpan.FromSeconds(5);
        var current = BlockAt(Volatile.Read(ref _position));
        for (var block = current; block <= current + _options.PrefetchBlocks; block++)
        {
            if (_options.MediaDuration is { } duration && block * _options.BlockSeconds >= duration)
            {
                break;
            }

            if (_done.Contains(block))
            {
                continue;
            }

            if (_failedAt.TryGetValue(block, out var failedAt))
            {
                var remaining = _options.FailureCooldown - Stopwatch.GetElapsedTime(failedAt);
                if (remaining > TimeSpan.Zero)
                {
                    wakeIn = remaining < wakeIn ? remaining : wakeIn;
                    continue;
                }
            }

            return block;
        }

        return -1;
    }

    private async Task ProcessAsync(int block, CancellationToken cancellationToken)
    {
        var cues = _options.Cache.ReadCues(_options.MediaKey, _setupKey, block);
        if (cues is null)
        {
            cues = await RecognizeAsync(block, cancellationToken).ConfigureAwait(false);
            _options.Cache.WriteCues(_options.MediaKey, _setupKey, block, cues);
        }

        Track.SetCues(block, cues);
        if (_translator is { } translator && _translationKey is not null && cues.Count > 0)
        {
            var translations = _options.Cache.ReadTranslations(_options.MediaKey, _setupKey, block, _translationKey);
            if (translations is null || translations.Count != cues.Count)
            {
                translations = await TranslateAsync(translator, block, cues, cancellationToken).ConfigureAwait(false);
                _options.Cache.WriteTranslations(_options.MediaKey, _setupKey, block, _translationKey, translations);
            }

            Track.SetTranslations(block, translations);
        }
    }

    private async Task<IReadOnlyList<SubtitleCue>> RecognizeAsync(int block, CancellationToken cancellationToken)
    {
        var start = block * _options.BlockSeconds;
        var end = start + _options.BlockSeconds;
        TimedClip? clip;
        try
        {
            clip = await _options.Retry.ExecuteAsync(
                ct => _options.Audio.GetClipAsync(Math.Max(0, start - _options.OverlapSeconds), end + _options.OverlapSeconds, ct),
                cancellationToken).ConfigureAwait(false);
        }
        catch (SubtitleServiceException ex)
        {
            throw new StageException(SubtitleStage.Audio, ex);
        }

        if (clip is null)
        {
            return [];
        }

        IReadOnlyList<SubtitleCue> relative;
        try
        {
            relative = await _options.Retry.ExecuteAsync(
                async ct =>
                {
                    await _recognitionLimit.WaitAsync(ct).ConfigureAwait(false);
                    return await _options.Recognizer.TranscribeAsync(clip.Clip, ct).ConfigureAwait(false);
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (SubtitleServiceException ex)
        {
            throw new StageException(SubtitleStage.Recognition, ex);
        }

        var cues = new List<SubtitleCue>();
        foreach (var cue in relative)
        {
            var absolute = cue with { Start = clip.Start + cue.Start, End = clip.Start + cue.End };
            var middle = (absolute.Start + absolute.End) / 2;
            if (middle >= start && middle < end)
            {
                cues.Add(absolute);
            }
        }

        _options.Log?.Invoke($"block {block}: {cues.Count} cues from {clip.Clip.Duration:0.0} s of audio at {clip.Start:0.0} s");
        return cues;
    }

    private async Task<IReadOnlyList<string>> TranslateAsync(ITranslator translator, int block, IReadOnlyList<SubtitleCue> cues, CancellationToken cancellationToken)
    {
        var target = _options.TargetLanguage!;
        var context = PreviousLines(block);
        var result = new List<string>(cues.Count);
        var batchSize = Math.Max(1, translator.MaxBatchSize);
        for (var offset = 0; offset < cues.Count; offset += batchSize)
        {
            var batch = cues.Skip(offset).Take(batchSize).Select(c => c.Text).ToList();
            try
            {
                var translated = await _options.Retry.ExecuteAsync(
                    async ct =>
                    {
                        await _translationLimit!.WaitAsync(ct).ConfigureAwait(false);
                        return await translator.TranslateAsync(batch, context, target, ct).ConfigureAwait(false);
                    },
                    cancellationToken).ConfigureAwait(false);
                result.AddRange(translated);
            }
            catch (SubtitleServiceException ex)
            {
                throw new StageException(SubtitleStage.Translation, ex);
            }

            context = batch.TakeLast(_options.ContextLines).ToList();
        }

        return result;
    }

    private List<string> PreviousLines(int block)
    {
        if (block == 0 || _options.ContextLines <= 0)
        {
            return [];
        }

        // Lines belong to the block their midpoint falls in, so a line that starts just before the block is its own.
        var start = block * _options.BlockSeconds;
        return Track.Lines.Where(l => (l.Start + l.End) / 2 < start).TakeLast(_options.ContextLines).Select(l => l.Original).ToList();
    }

    private sealed class StageException(SubtitleStage stage, SubtitleServiceException error) : Exception(error.Message, error)
    {
        public SubtitleStage Stage { get; } = stage;

        public SubtitleServiceException Error { get; } = error;
    }
}
