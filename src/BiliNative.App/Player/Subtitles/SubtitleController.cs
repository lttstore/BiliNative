using System.ComponentModel;
using System.Diagnostics;
using BiliNative.App.Navigation;
using BiliNative.App.Pages;
using BiliNative.App.Services;
using BiliNative.Network.Models;
using BiliNative.Subtitles;
using BiliNative.Subtitles.Audio;
using BiliNative.Subtitles.Pipeline;
using BiliNative.Subtitles.Recognition;
using BiliNative.Subtitles.Services;
using BiliNative.Subtitles.Translation;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;

namespace BiliNative.App.Player.Subtitles;

/// <summary>
/// Automatic subtitles of one player window: starts a <see cref="RecognitionSession"/> for each video that is played
/// from DASH streams, follows playback with it, renders its lines on the <see cref="SubtitleLayer"/> and keeps the
/// control bar menu up to date. The layer only reads a <see cref="SubtitleTrack"/>, so other subtitle sources can
/// fill the same track later.
/// </summary>
internal sealed class SubtitleController : IDisposable
{
    private const string Referer = "https://www.bilibili.com/";
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(50);

    private readonly PlayerViewModel _vm;
    private readonly SubtitleLayer _layer;
    private readonly SubtitleMenu _menu;
    private readonly DispatcherQueue _dispatcher;
    private readonly DispatcherQueueTimer _timer;
    private readonly string _userAgent;

    /// <summary>The video the current streams belong to, with its audio; null for local files or progressive streams.</summary>
    private (long Cid, DashStream Audio, double Duration)? _media;

    private RecognitionSession? _session;
    private SubtitleTrack? _track;
    private string? _problem;

    /// <summary>Whether subtitles are on in this window; follows the setting until the user flips the menu switch.</summary>
    private bool _active = SubtitleServices.Settings.RecognitionEnabled;

    /// <summary>The recognition setting as last seen, to tell when it is turned on or off.</summary>
    private bool _enabledSetting = SubtitleServices.Settings.RecognitionEnabled;

    /// <summary>What the running session was built from (<see cref="SessionSignature"/>).</summary>
    private string? _signature;
    private int _trackChangedQueued;

    private double _anchorPosition;
    private long _anchorTicks;
    private IReadOnlyList<SubtitleLine> _shown = [];

    public SubtitleController(PlayerViewModel vm, SubtitleLayer layer, SubtitleMenu menu, DispatcherQueue dispatcher, string userAgent)
    {
        _vm = vm;
        _layer = layer;
        _menu = menu;
        _dispatcher = dispatcher;
        _userAgent = userAgent;
        _timer = dispatcher.CreateTimer();
        _timer.Interval = Tick;
        _timer.Tick += (_, _) => Render();

        vm.PropertyChanged += OnViewModelChanged;
        vm.SeekRequested += OnSeek;
        menu.ActiveChanged += OnActiveChanged;
        menu.DisplayModeSelected += OnDisplayModeSelected;
        menu.SettingsRequested += OpenSettings;
        SubtitleServices.SettingsChanged += OnSettingsChanged;
        UpdateMenu();
    }

    /// <summary>Called when a video's play URL has been fetched and its streams are about to load.</summary>
    public void OnStreamsLoaded(long cid, PlayUrlInfo playUrl)
    {
        var audio = playUrl.Audios
            .Where(a => a.Codecs.StartsWith("mp4a", StringComparison.Ordinal) && a.Initialization is not null && a.IndexRange is not null)
            .MinBy(a => a.Bandwidth);
        var duration = playUrl.TimeLengthMilliseconds > 0 ? playUrl.TimeLengthMilliseconds / 1000.0 : playUrl.DashDurationSeconds;
        _media = audio is null ? null : (cid, audio, duration);
        Restart();
    }

    public void Dispose()
    {
        _vm.PropertyChanged -= OnViewModelChanged;
        _vm.SeekRequested -= OnSeek;
        SubtitleServices.SettingsChanged -= OnSettingsChanged;
        StopSession();
        _timer.Stop();
    }

    #region Session

    private void Restart()
    {
        StopSession();
        _problem = null;
        var settings = SubtitleServices.Settings;
        _signature = SessionSignature(settings);
        _layer.Apply(settings);
        if (!_active || _media is not { } media || !SubtitleServices.IsRecognitionReady(settings))
        {
            UpdateMenu();
            return;
        }

        ISpeechRecognizer recognizer;
        ITranslator? translator = null;
        try
        {
            recognizer = SubtitleServices.CreateRecognizer(settings);
        }
        catch (SubtitleServiceException ex)
        {
            _problem = "自动字幕未启动：" + SubtitleServices.Describe(ex);
            UpdateMenu();
            return;
        }

        if (settings.ShowsTranslation)
        {
            try
            {
                translator = SubtitleServices.CreateTranslator(settings);
            }
            catch (SubtitleServiceException ex)
            {
                _problem = "字幕翻译未启动：" + SubtitleServices.Describe(ex);
            }
        }

        var source = new DashAudioClipSource(
            SubtitleServices.Http,
            new DashAudioStream([.. media.Audio.AllUrls], (media.Audio.Initialization!.Value.Start, media.Audio.Initialization.Value.End),
                (media.Audio.IndexRange!.Value.Start, media.Audio.IndexRange.Value.End)),
            [new("User-Agent", _userAgent), new("Referer", Referer)],
            SubtitleServices.Cache.WorkDirectory);
        var session = new RecognitionSession(new RecognitionSessionOptions
        {
            MediaKey = media.Cid.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Audio = source,
            Recognizer = recognizer,
            Translator = translator,
            TargetLanguage = translator is null ? null : TranslationLanguage.Find(settings.TargetLanguage),
            Cache = SubtitleServices.Cache,
            MediaDuration = media.Duration > 0 ? media.Duration : null,
            Log = line => AppLog.Write("subtitles", line),
        });
        session.ProblemOccurred += problem => _dispatcher.TryEnqueue(() => OnProblem(session, problem));
        session.Recovered += () => _dispatcher.TryEnqueue(() =>
        {
            if (_session == session)
            {
                _problem = null;
                UpdateMenu();
            }
        });
        session.Track.Changed += () => QueueTrackChanged(session);
        _session = session;
        _track = session.Track;
        AppLog.Write("subtitles", $"start cid {media.Cid} with {recognizer.CacheKey}" + (translator is null ? string.Empty : $", translate with {translator.CacheKey}"));
        session.Start(_vm.Position);
        Anchor(_vm.Position);
        _timer.Start();
        _layer.ShowStatus("正在生成字幕…", TimeSpan.FromSeconds(6));
        UpdateMenu();
    }

    private void StopSession()
    {
        _session?.Dispose();
        _session = null;
        _track = null;
        _timer.Stop();
        _shown = [];
        _layer.Show([]);
        _layer.HideStatus();
    }

    private void OnProblem(RecognitionSession session, SubtitleProblem problem)
    {
        if (_session != session)
        {
            return;
        }

        var reason = SubtitleServices.Describe(problem.Error);
        string text;
        TimeSpan duration;
        if (problem.WillRetry)
        {
            text = problem.Stage switch
            {
                SubtitleStage.Audio => $"获取音频失败（{reason}），稍后自动重试",
                SubtitleStage.Translation => $"字幕翻译暂时失败（{reason}），稍后自动重试",
                _ => $"字幕识别暂时失败（{reason}），稍后自动重试",
            };
            duration = TimeSpan.FromSeconds(5);
        }
        else
        {
            text = problem.Stage == SubtitleStage.Translation
                ? $"字幕翻译已停止：{reason}，请在设置中检查"
                : $"自动字幕已停止：{reason}，请在设置中检查";
            duration = TimeSpan.FromSeconds(8);
        }

        _problem = text;
        _layer.ShowStatus(text, duration);
        UpdateMenu();
    }

    private void QueueTrackChanged(RecognitionSession session)
    {
        if (Interlocked.Exchange(ref _trackChangedQueued, 1) == 1)
        {
            return;
        }

        _dispatcher.TryEnqueue(() =>
        {
            Volatile.Write(ref _trackChangedQueued, 0);
            if (_session == session)
            {
                _shown = [];
                Render();
            }
        });
    }

    #endregion

    #region Playback clock

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlayerViewModel.Position):
                Anchor(_vm.Position);
                _session?.SetPosition(_vm.Position);
                break;
            case nameof(PlayerViewModel.IsPlaying):
            case nameof(PlayerViewModel.Speed):
            case nameof(PlayerViewModel.IsBuffering):
                Anchor(_vm.Position);
                break;
            case nameof(PlayerViewModel.Request):
            case nameof(PlayerViewModel.CurrentCid):
                // Another video, part or a local file: nothing of the previous streams applies any more.
                _media = null;
                StopSession();
                UpdateMenu();
                break;
        }
    }

    private void OnSeek(double seconds)
    {
        Anchor(seconds);
        _session?.SetPosition(seconds);
        _shown = [];
        Render();
    }

    /// <summary>Position updates arrive a few times a second; between them the clock runs on at the playback speed.</summary>
    private void Anchor(double position)
    {
        _anchorPosition = position;
        _anchorTicks = Stopwatch.GetTimestamp();
    }

    private double Now()
    {
        if (!_vm.IsPlaying || _vm.IsBuffering)
        {
            return _anchorPosition;
        }

        var elapsed = Stopwatch.GetElapsedTime(_anchorTicks).TotalSeconds;
        return _anchorPosition + Math.Min(elapsed, 1) * _vm.Speed;
    }

    private void Render()
    {
        if (_track is not { } track)
        {
            return;
        }

        var lines = track.At(Now());
        if (lines.Count == _shown.Count && lines.SequenceEqual(_shown))
        {
            return;
        }

        _shown = lines;
        _layer.Show(lines);
    }

    #endregion

    #region Settings and menu

    /// <summary>
    /// Appearance and display changes apply to the running session; changes of service, model, language, key or
    /// translation start a new one. Turning the setting on or off also turns this window on or off.
    /// </summary>
    private void OnSettingsChanged()
    {
        if (!_dispatcher.HasThreadAccess)
        {
            _dispatcher.TryEnqueue(OnSettingsChanged);
            return;
        }

        var settings = SubtitleServices.Settings;
        if (settings.RecognitionEnabled != _enabledSetting)
        {
            _enabledSetting = settings.RecognitionEnabled;
            _active = settings.RecognitionEnabled;
        }

        if (SessionSignature(settings) != _signature || (_session is null) == _active)
        {
            Restart();
            return;
        }

        _layer.Apply(settings);
        _shown = [];
        Render();
        UpdateMenu();
    }

    /// <summary>The settings a session depends on, with the keys reduced to a fingerprint.</summary>
    private static string SessionSignature(SubtitleSettings settings)
    {
        var recognitionKey = SubtitleServices.Credentials.Get(SubtitleServices.RecognitionKeyName(settings));
        var translationKey = SubtitleServices.Credentials.Get(SubtitleServices.TranslationKeyName(settings));
        return string.Join('|',
            settings.RecognitionEnabled, settings.RecognitionProvider, settings.OpenAiPreset, settings.OpenAiEndpoint, settings.OpenAiModel,
            settings.DeepgramEndpoint, settings.DeepgramModel, settings.GeminiRecognitionEndpoint, settings.GeminiRecognitionModel,
            settings.SourceLanguage, recognitionKey?.GetHashCode(),
            settings.ShowsTranslation, settings.ShowsTranslation ? string.Join('|', settings.TranslationProvider, settings.DeepLEndpoint,
                settings.OpenAiChatEndpoint, settings.OpenAiChatModel, settings.AnthropicEndpoint, settings.AnthropicModel,
                settings.GeminiEndpoint, settings.GeminiModel, settings.TargetLanguage, translationKey?.GetHashCode()) : null);
    }

    private void OnActiveChanged(bool active)
    {
        _active = active;
        Restart();
    }

    private void OnDisplayModeSelected(string mode)
    {
        SubtitleServices.Settings.DisplayMode = mode;
        SubtitleServices.NotifyChanged();
    }

    private void UpdateMenu()
    {
        var settings = SubtitleServices.Settings;
        string status;
        var canActivate = false;
        if (!settings.RecognitionEnabled)
        {
            status = "未开启自动字幕，可在设置中开启并配置识别服务";
        }
        else if (!SubtitleServices.IsRecognitionReady(settings))
        {
            status = "尚未填写识别服务的 API Key";
        }
        else if (_media is null)
        {
            status = "当前视频暂不支持自动字幕";
        }
        else
        {
            canActivate = true;
            status = _problem ?? (_active ? ServiceName(settings) : "已关闭");
        }

        _menu.Update(_session is not null, canActivate, status, settings.TranslationEnabled ? settings.DisplayMode : null);
    }

    private static string ServiceName(SubtitleSettings settings)
    {
        var recognition = settings.RecognitionProvider switch
        {
            SubtitleSettings.RecognitionDeepgram => $"Deepgram · {settings.DeepgramModel}",
            SubtitleSettings.RecognitionGemini => $"Gemini · {settings.GeminiRecognitionModel}",
            _ => $"{TranscriptionPreset.Find(settings.OpenAiPreset).Name} · {settings.OpenAiModel}",
        };
        return settings.ShowsTranslation ? $"{recognition}，翻译为{TranslationLanguage.Find(settings.TargetLanguage).DisplayName}" : recognition;
    }

    private static void OpenSettings()
    {
        if (App.MainWindow is not { } main)
        {
            return;
        }

        main.Navigate(AppRoutes.Settings, new NavigationArgs(SettingsPage.SubtitlesParameter));
        if (main.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
        {
            presenter.Restore();
        }

        main.AppWindow.Show();
        main.Activate();
    }

    #endregion
}
