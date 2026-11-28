using BiliNative.App.Controls;
using BiliNative.App.Services;
using BiliNative.Subtitles.Recognition;
using BiliNative.Subtitles.Services;
using BiliNative.Subtitles.Translation;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BiliNative.App.Pages.Settings;

/// <summary>The 字幕与翻译 tab of the settings page: recognition, translation, appearance and cache.</summary>
public sealed partial class SubtitleSettingsView : UserControl
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(45);

    private static readonly (string Id, string Text)[] RecognitionProviders =
    [
        (SubtitleSettings.RecognitionOpenAi, "OpenAI 兼容接口"),
        (SubtitleSettings.RecognitionDeepgram, "Deepgram"),
        (SubtitleSettings.RecognitionGemini, "Gemini"),
    ];

    private static readonly (string Id, string Text)[] SourceLanguages =
    [
        ("auto", "自动检测"),
        ("zh", "中文"),
        ("ja", "日语"),
        ("en", "英语"),
        ("ko", "韩语"),
    ];

    private static readonly (string Id, string Text, string Endpoint, string Hint)[] TranslationProviders =
    [
        (SubtitleSettings.TranslationDeepL, "DeepL", "留空时按 Key 自动选择免费版或专业版地址",
            "在 deepl.com 注册 DeepL API（免费版每月 50 万字符）；以 :fx 结尾的免费版 Key 使用 api-free.deepl.com。"),
        (SubtitleSettings.TranslationOpenAi, "OpenAI 兼容（Chat Completions）", OpenAiChatTranslator.DefaultEndpoint,
            "填写 OpenAI 或任意兼容 /chat/completions 的服务地址（含 /v1）、API Key 与模型名称。"),
        (SubtitleSettings.TranslationAnthropic, "Anthropic（Messages）", AnthropicTranslator.DefaultEndpoint,
            "填写 Anthropic 或兼容 /v1/messages 的服务地址、API Key 与模型名称。"),
        (SubtitleSettings.TranslationGemini, "Gemini（generateContent）", GeminiTranslator.DefaultEndpoint,
            "填写 Gemini API 或兼容网关地址、API Key 与模型名称；Key 可在 Google AI Studio 创建。"),
    ];

    private readonly SubtitleSettings _settings = SubtitleServices.Settings;
    private bool _syncing;
    private CancellationTokenSource? _recognitionTest;
    private CancellationTokenSource? _translationTest;

    public SubtitleSettingsView()
    {
        InitializeComponent();

        Menu(RecognitionProviderButton, () => RecognitionProviders.Select(p => Item(p.Text, p.Id == _settings.RecognitionProvider, () =>
        {
            _settings.RecognitionProvider = p.Id;
            SaveAndSync();
        })), 260);
        Menu(PresetButton, () => TranscriptionPreset.All.Select(p => Item(p.Name, p.Id == _settings.OpenAiPreset, () =>
        {
            _settings.OpenAiPreset = p.Id;
            _settings.OpenAiEndpoint = p.Endpoint;
            _settings.OpenAiModel = p.Model;
            SaveAndSync();
        })), 260);
        Menu(SourceLanguageButton, () => SourceLanguages.Select(l => Item(l.Text, l.Id == _settings.SourceLanguage, () =>
        {
            _settings.SourceLanguage = l.Id;
            SaveAndSync();
        })), 260);
        Menu(TranslationProviderButton, () => TranslationProviders.Select(p => Item(p.Text, p.Id == _settings.TranslationProvider, () =>
        {
            _settings.TranslationProvider = p.Id;
            SaveAndSync();
        })), 320);
        Menu(TargetLanguageButton, () => TranslationLanguage.All.Select(l => Item(l.DisplayName, l.Code == _settings.TargetLanguage, () =>
        {
            _settings.TargetLanguage = l.Code;
            SaveAndSync();
        })), 260);
        Menu(CacheLimitButton, () => SubtitleSettings.CacheLimitsMb.Select(mb => Item(LimitText(mb), mb == _settings.CacheLimitMb, () =>
        {
            _settings.CacheLimitMb = mb;
            SaveAndSync();
        })), 200);

        foreach (var (panel, apply) in new (Panel, Action<string>)[]
        {
            (FontSizeOptions, v => _settings.FontSize = v),
            (PositionOptions, v => _settings.Position = v),
            (BackgroundOptions, v => _settings.Background = v),
        })
        {
            foreach (var radio in panel.Children.OfType<RadioButton>())
            {
                radio.Checked += (s, _) =>
                {
                    if (!_syncing)
                    {
                        apply((string)((RadioButton)s).Tag);
                        SubtitleServices.NotifyChanged();
                    }
                };
            }
        }

        Sync();
        Loaded += (_, _) => RefreshCacheSize();
        Unloaded += (_, _) =>
        {
            _recognitionTest?.Cancel();
            _translationTest?.Cancel();
        };
    }

    private void Menu(Button button, Func<IEnumerable<BiliMenuItem>> items, double width)
    {
        var menu = new BiliMenu(button, MenuTrigger.Click, () => [.. items()], width, MenuStyle.Select);
        menu.OpenChanged += open => VisualStateManager.GoToState(button, open ? "Open" : "Closed", true);
    }

    private static BiliMenuItem Item(string text, bool selected, Action invoke) => new(text, invoke, IsSelected: selected);

    private static string LimitText(int mb) => mb >= 1000 ? $"{mb / 1000} GB" : $"{mb} MB";

    private void SaveAndSync()
    {
        SubtitleServices.NotifyChanged();
        Sync();
    }

    #region Sync

    private void Sync()
    {
        _syncing = true;
        try
        {
            var openAi = _settings.RecognitionProvider == SubtitleSettings.RecognitionOpenAi;
            var preset = TranscriptionPreset.Find(_settings.OpenAiPreset);
            RecognitionToggle.IsChecked = _settings.RecognitionEnabled;
            RecognitionProviderButton.Content = RecognitionProviders.First(p => p.Id == _settings.RecognitionProvider).Text;
            PresetRow.Visibility = openAi ? Visibility.Visible : Visibility.Collapsed;
            PresetButton.Content = preset.Name;
            (RecognitionEndpointBox.Text, RecognitionEndpointBox.PlaceholderText, RecognitionModelBox.Text, RecognitionModelBox.PlaceholderText) =
                _settings.RecognitionProvider switch
                {
                    SubtitleSettings.RecognitionDeepgram => (_settings.DeepgramEndpoint ?? string.Empty, DeepgramOptions.DefaultEndpoint, _settings.DeepgramModel, "nova-3"),
                    SubtitleSettings.RecognitionGemini => (_settings.GeminiRecognitionEndpoint ?? string.Empty, GeminiTranscriptionOptions.DefaultEndpoint,
                        _settings.GeminiRecognitionModel, GeminiTranscriptionOptions.DefaultModel),
                    _ => (_settings.OpenAiEndpoint, "例如 https://api.groq.com/openai/v1", _settings.OpenAiModel, "例如 whisper-large-v3-turbo"),
                };
            SourceLanguageButton.Content = SourceLanguages.First(l => l.Id == _settings.SourceLanguage).Text;
            SyncKey(RecognitionKeyBox, RecognitionKeyClearButton, SubtitleServices.RecognitionKeyName(_settings),
                openAi && !preset.KeyRequired ? "可选，服务需要时填写" : "必填");
            RecognitionHint.Text = RecognitionHintText(preset);

            var provider = TranslationProviders.First(p => p.Id == _settings.TranslationProvider);
            TranslationToggle.IsChecked = _settings.TranslationEnabled;
            TranslationProviderButton.Content = provider.Text;
            TranslationEndpointBox.Text = TranslationEndpoint() ?? string.Empty;
            TranslationEndpointBox.PlaceholderText = provider.Endpoint;
            TranslationModelRow.Visibility = provider.Id == SubtitleSettings.TranslationDeepL ? Visibility.Collapsed : Visibility.Visible;
            TranslationModelBox.Text = TranslationModel() ?? string.Empty;
            TargetLanguageButton.Content = TranslationLanguage.Find(_settings.TargetLanguage).DisplayName;
            DisplayOriginalRadio.IsChecked = _settings.DisplayMode == SubtitleSettings.DisplayOriginal;
            DisplayTranslationRadio.IsChecked = _settings.DisplayMode == SubtitleSettings.DisplayTranslation;
            DisplayBilingualRadio.IsChecked = _settings.DisplayMode == SubtitleSettings.DisplayBilingual;
            SyncKey(TranslationKeyBox, TranslationKeyClearButton, SubtitleServices.TranslationKeyName(_settings), "必填");
            TranslationHint.Text = provider.Hint;

            Check(FontSizeOptions, _settings.FontSize);
            Check(PositionOptions, _settings.Position);
            Check(BackgroundOptions, _settings.Background);
            CacheLimitButton.Content = LimitText(_settings.CacheLimitMb);
        }
        finally
        {
            _syncing = false;
        }
    }

    private string RecognitionHintText(TranscriptionPreset preset)
    {
        var missingKey = SubtitleServices.RecognitionNeedsKey(_settings) && !SubtitleServices.Credentials.Has(SubtitleServices.RecognitionKeyName(_settings));
        var hint = _settings.RecognitionProvider switch
        {
            SubtitleSettings.RecognitionDeepgram => "在 console.deepgram.com 注册并创建 API Key，新账号附带免费额度；推荐模型 nova-3，支持中文、日语和英语。",
            SubtitleSettings.RecognitionGemini =>
                "在 Google AI Studio 创建 API Key，免费层有用量限制；默认模型 gemini-3.5-transcribe，开启词级时间戳后识别准确率可能略有下降。中国大陆无法直接访问，需要通过系统代理。",
            _ => preset.Hint,
        };
        return missingKey ? "尚未填写 API Key，自动字幕需要它才能工作。" + hint : hint;
    }

    /// <summary>An existing key is never shown: the box stays empty with a placeholder saying a key is saved.</summary>
    private static void SyncKey(PasswordBox box, Button clear, string name, string emptyPlaceholder)
    {
        var saved = SubtitleServices.Credentials.Has(name);
        box.Password = string.Empty;
        box.PlaceholderText = saved ? "已保存，输入新的 Key 可替换" : emptyPlaceholder;
        clear.Visibility = saved ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void Check(Panel options, string value)
    {
        foreach (var radio in options.Children.OfType<RadioButton>())
        {
            radio.IsChecked = (string)radio.Tag == value;
        }
    }

    private string? TranslationEndpoint() => _settings.TranslationProvider switch
    {
        SubtitleSettings.TranslationOpenAi => _settings.OpenAiChatEndpoint,
        SubtitleSettings.TranslationAnthropic => _settings.AnthropicEndpoint,
        SubtitleSettings.TranslationGemini => _settings.GeminiEndpoint,
        _ => _settings.DeepLEndpoint,
    };

    private string? TranslationModel() => _settings.TranslationProvider switch
    {
        SubtitleSettings.TranslationOpenAi => _settings.OpenAiChatModel,
        SubtitleSettings.TranslationAnthropic => _settings.AnthropicModel,
        SubtitleSettings.TranslationGemini => _settings.GeminiModel,
        _ => null,
    };

    private void RefreshCacheSize()
    {
        var bytes = SubtitleServices.Cache.GetSize();
        CacheSizeText.Text = bytes >= 1024 * 1024 ? $"{bytes / 1024d / 1024:0.0} MB" : $"{Math.Ceiling(bytes / 1024d):0} KB";
    }

    #endregion

    #region Recognition

    private void OnRecognitionToggleClick(object sender, RoutedEventArgs e)
    {
        _settings.RecognitionEnabled = RecognitionToggle.IsChecked == true;
        SaveAndSync();
    }

    private void OnRecognitionFieldLostFocus(object sender, RoutedEventArgs e)
    {
        if (!CommitRecognitionFields())
        {
            return;
        }

        SaveAndSync();
    }

    /// <summary>Copies the address and model boxes into the settings; returns whether anything changed.</summary>
    private bool CommitRecognitionFields()
    {
        var endpoint = RecognitionEndpointBox.Text.Trim();
        var model = RecognitionModelBox.Text.Trim();
        if (_settings.RecognitionProvider == SubtitleSettings.RecognitionOpenAi)
        {
            if (endpoint == _settings.OpenAiEndpoint && model == _settings.OpenAiModel)
            {
                return false;
            }

            _settings.OpenAiEndpoint = endpoint;
            _settings.OpenAiModel = model;
            return true;
        }

        var optionalEndpoint = endpoint.Length == 0 ? null : endpoint;
        if (_settings.RecognitionProvider == SubtitleSettings.RecognitionGemini)
        {
            var geminiModel = model.Length == 0 ? GeminiTranscriptionOptions.DefaultModel : model;
            if (optionalEndpoint == _settings.GeminiRecognitionEndpoint && geminiModel == _settings.GeminiRecognitionModel)
            {
                return false;
            }

            _settings.GeminiRecognitionEndpoint = optionalEndpoint;
            _settings.GeminiRecognitionModel = geminiModel;
            return true;
        }

        var deepgramModel = model.Length == 0 ? "nova-3" : model;
        if (optionalEndpoint == _settings.DeepgramEndpoint && deepgramModel == _settings.DeepgramModel)
        {
            return false;
        }

        _settings.DeepgramEndpoint = optionalEndpoint;
        _settings.DeepgramModel = deepgramModel;
        return true;
    }

    private void OnRecognitionKeyLostFocus(object sender, RoutedEventArgs e) => CommitKey(RecognitionKeyBox, SubtitleServices.RecognitionKeyName(_settings));

    private void OnRecognitionKeyClearClick(object sender, RoutedEventArgs e)
    {
        SubtitleServices.Credentials.Set(SubtitleServices.RecognitionKeyName(_settings), null);
        SaveAndSync();
    }

    private async void OnRecognitionTestClick(object sender, RoutedEventArgs e)
    {
        CommitRecognitionFields();
        CommitKey(RecognitionKeyBox, SubtitleServices.RecognitionKeyName(_settings));
        _recognitionTest?.Cancel();
        var cts = _recognitionTest = new CancellationTokenSource(TestTimeout);
        await RunTestAsync(RecognitionTestButton, RecognitionTestStatus, ct => SubtitleServices.CreateRecognizer(_settings).TestAsync(ct), cts.Token);
    }

    #endregion

    #region Translation

    private void OnTranslationToggleClick(object sender, RoutedEventArgs e)
    {
        _settings.TranslationEnabled = TranslationToggle.IsChecked == true;
        SaveAndSync();
    }

    private void OnTranslationFieldLostFocus(object sender, RoutedEventArgs e)
    {
        if (CommitTranslationFields())
        {
            SaveAndSync();
        }
    }

    private bool CommitTranslationFields()
    {
        var endpoint = TranslationEndpointBox.Text.Trim() is { Length: > 0 } text ? text : null;
        var model = TranslationModelBox.Text.Trim();
        if (endpoint == TranslationEndpoint() && (TranslationModel() is null || model == TranslationModel()))
        {
            return false;
        }

        switch (_settings.TranslationProvider)
        {
            case SubtitleSettings.TranslationOpenAi:
                _settings.OpenAiChatEndpoint = endpoint;
                _settings.OpenAiChatModel = model;
                break;
            case SubtitleSettings.TranslationAnthropic:
                _settings.AnthropicEndpoint = endpoint;
                _settings.AnthropicModel = model;
                break;
            case SubtitleSettings.TranslationGemini:
                _settings.GeminiEndpoint = endpoint;
                _settings.GeminiModel = model;
                break;
            default:
                _settings.DeepLEndpoint = endpoint;
                break;
        }

        return true;
    }

    private void OnTranslationKeyLostFocus(object sender, RoutedEventArgs e) => CommitKey(TranslationKeyBox, SubtitleServices.TranslationKeyName(_settings));

    private void OnTranslationKeyClearClick(object sender, RoutedEventArgs e)
    {
        SubtitleServices.Credentials.Set(SubtitleServices.TranslationKeyName(_settings), null);
        SaveAndSync();
    }

    private void OnDisplayModeChecked(object sender, RoutedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }

        _settings.DisplayMode = (string)((RadioButton)sender).Tag;
        SubtitleServices.NotifyChanged();
    }

    private async void OnTranslationTestClick(object sender, RoutedEventArgs e)
    {
        CommitTranslationFields();
        CommitKey(TranslationKeyBox, SubtitleServices.TranslationKeyName(_settings));
        _translationTest?.Cancel();
        var cts = _translationTest = new CancellationTokenSource(TestTimeout);
        await RunTestAsync(TranslationTestButton, TranslationTestStatus, ct => SubtitleServices.CreateTranslator(_settings).TestAsync(ct), cts.Token);
    }

    #endregion

    #region Keys, tests, cache

    /// <summary>Stores a newly typed key; an empty box keeps the saved one.</summary>
    private void CommitKey(PasswordBox box, string name)
    {
        if (box.Password.Trim().Length == 0)
        {
            return;
        }

        if (!SubtitleServices.Credentials.Set(name, box.Password))
        {
            AppLog.Write("subtitles", "saving an API key failed");
        }

        SaveAndSync();
    }

    private async Task RunTestAsync(Button button, TextBlock status, Func<CancellationToken, Task> test, CancellationToken cancellationToken)
    {
        button.IsEnabled = false;
        status.Foreground = ThemeBrushes.Get(this, "Text3Brush");
        status.Text = "正在测试…";
        try
        {
            await Task.Run(() => test(cancellationToken), cancellationToken);
            status.Foreground = ThemeBrushes.Get(this, "SuccessGreenBrush");
            status.Text = "连接成功";
        }
        catch (SubtitleServiceException ex)
        {
            status.Foreground = ThemeBrushes.Get(this, "StressRedBrush");
            status.Text = "连接失败：" + SubtitleServices.DescribeWithDetail(ex);
        }
        catch (OperationCanceledException)
        {
            if (IsLoaded)
            {
                status.Foreground = ThemeBrushes.Get(this, "StressRedBrush");
                status.Text = "连接失败：测试超时";
            }
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private void OnClearCacheClick(object sender, RoutedEventArgs e)
    {
        SubtitleServices.Cache.Clear();
        RefreshCacheSize();
    }

    #endregion
}
