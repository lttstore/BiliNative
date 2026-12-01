using System.Runtime.InteropServices;
using BiliNative.App.Controls;
using BiliNative.App.Navigation;
using BiliNative.App.Services;
using BiliNative.Download;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Windows.Storage.Pickers;

namespace BiliNative.App.Pages;

public sealed partial class SettingsPage : Page
{
    /// <summary>Navigation parameter: opens the 字幕与翻译 tab.</summary>
    public const string SubtitlesParameter = "subtitles";

    private const int GeneralTab = 0;
    private const int PlaybackTab = 1;
    private const int SubtitlesTab = 2;
    private const int NetworkTab = 3;

    private readonly DownloadSettings _download = AppSettings.Current.Download;
    private bool _syncingUi;

    public SettingsPage()
    {
        InitializeComponent();

        SyncThemeUi();
        SyncDownloadUi();
        ConfirmLinksCheck.IsChecked = AppSettings.Current.ConfirmExternalLinks;
        PreviewUpdatesCheck.IsChecked = AppSettings.Current.UsePreviewUpdates;
        VersionText.Text = $"BiliNative {UpdateService.CurrentVersion}";
        SyncUpdateUi();

        SectionTabs.SetItems(["基础设置", "播放与画质", "字幕与翻译", "网络设置"]);
        SectionTabs.SelectionChanged += (_, index) => ShowTab(index);
        ShowTab(GeneralTab);

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    #region Lifetime

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        var parameter = e.Parameter is NavigationArgs args ? args.Parameter : e.Parameter;
        if (parameter is SubtitlesParameter)
        {
            ShowTab(SubtitlesTab);
        }
    }

    private void ShowTab(int index)
    {
        SectionTabs.SelectedIndex = index;
        GeneralPanel.Visibility = index == GeneralTab ? Visibility.Visible : Visibility.Collapsed;
        PlaybackPanel.Visibility = index == PlaybackTab ? Visibility.Visible : Visibility.Collapsed;
        SubtitlePanel.Visibility = index == SubtitlesTab ? Visibility.Visible : Visibility.Collapsed;
        NetworkPanel.Visibility = index == NetworkTab ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateService.StateChanged += OnUpdateStateChanged;
        if (App.MainWindow is { } window)
        {
            window.ThemePreferenceChanged += SyncThemeUi;
        }

        SyncThemeUi();
        SyncUpdateUi();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        UpdateService.StateChanged -= OnUpdateStateChanged;
        if (App.MainWindow is { } window)
        {
            window.ThemePreferenceChanged -= SyncThemeUi;
        }
    }

    #endregion

    #region Theme

    private void SyncThemeUi()
    {
        var theme = AppSettings.Current.ThemeValue;
        _syncingUi = true;
        ThemeSystemRadio.IsChecked = theme == ElementTheme.Default;
        ThemeLightRadio.IsChecked = theme == ElementTheme.Light;
        ThemeDarkRadio.IsChecked = theme == ElementTheme.Dark;
        _syncingUi = false;
    }

    private void OnThemeChecked(object sender, RoutedEventArgs e)
    {
        if (_syncingUi)
        {
            return;
        }

        App.MainWindow?.SetThemePreference(((RadioButton)sender).Tag switch
        {
            "light" => ElementTheme.Light,
            "dark" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        });
    }

    #endregion

    #region Download

    private void SyncDownloadUi()
    {
        DownloadDirectoryText.Text = _download.ResolvedDirectory;
        BiliToolTip.SetText(DownloadDirectoryText, _download.ResolvedDirectory);
        ResetDirectoryButton.IsEnabled = _download.Directory is not null;

        _syncingUi = true;
        AudioM4aRadio.IsChecked = _download.AudioFormatValue == AudioExportFormat.M4a;
        AudioMp3Radio.IsChecked = _download.AudioFormatValue == AudioExportFormat.Mp3;
        _syncingUi = false;
    }

    private async void OnChangeDirectoryClick(object sender, RoutedEventArgs e)
    {
        if (App.MainWindow is not { } window)
        {
            return;
        }

        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.Downloads };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));

        string? path;
        try
        {
            path = (await picker.PickSingleFolderAsync())?.Path;
        }
        catch (COMException ex)
        {
            AppLog.Write("settings", $"folder picker failed: {ex.Message}");
            BiliToast.Show(this, "无法打开文件夹选择窗口");
            return;
        }

        // Library and virtual folders have no file system path.
        if (string.IsNullOrEmpty(path))
        {
            return;
        }
        SetDownloadDirectory(string.Equals(
            Path.TrimEndingDirectorySeparator(path),
            Path.TrimEndingDirectorySeparator(DownloadSettings.DefaultDirectory),
            StringComparison.OrdinalIgnoreCase) ? null : path);
    }

    private void OnResetDirectoryClick(object sender, RoutedEventArgs e) => SetDownloadDirectory(null);

    private void SetDownloadDirectory(string? directory)
    {
        _download.Directory = directory;
        _download.Normalize();
        AppSettings.Current.Save();
        SyncDownloadUi();
    }

    private void OnChangeDirectoryPointerEntered(object sender, PointerRoutedEventArgs e)
        => ChangeDirectoryText.Foreground = Brush("BrandPinkBrush");

    private void OnChangeDirectoryPointerExited(object sender, PointerRoutedEventArgs e)
        => ChangeDirectoryText.Foreground = Brush("Text2Brush");

    private void OnAudioFormatChecked(object sender, RoutedEventArgs e)
    {
        if (_syncingUi)
        {
            return;
        }
        _download.AudioFormatValue = ((RadioButton)sender).Tag is "mp3" ? AudioExportFormat.Mp3 : AudioExportFormat.M4a;
        AppSettings.Current.Save();
    }

    #endregion

    #region Links

    private void OnConfirmLinksClick(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.ConfirmExternalLinks = ConfirmLinksCheck.IsChecked == true;
        AppSettings.Current.Save();
    }

    #endregion

    #region Updates

    private void OnPreviewUpdatesClick(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.UsePreviewUpdates = PreviewUpdatesCheck.IsChecked == true;
        AppSettings.Current.Save();
        // What the last check offered may belong to the channel just left.
        _ = UpdateService.CheckAsync();
    }

    #endregion

    #region Helpers

    private Microsoft.UI.Xaml.Media.Brush Brush(string key) => ThemeBrushes.Get(this, key);

    #endregion

    #region About

    private void OnUpdateStateChanged() => DispatcherQueue.TryEnqueue(SyncUpdateUi);

    private void SyncUpdateUi()
    {
        var state = UpdateService.State;
        UpdateStatusText.Text = state switch
        {
            UpdateState.Checking => "正在检查更新…",
            UpdateState.Available => $"发现新版本 {UpdateService.Offer?.Version}。",
            UpdateState.UpToDate => "已是最新版本。",
            UpdateState.Failed => "检查更新失败，请稍后再试。",
            UpdateState.NotInstalled => "当前为开发版本，安装版才能自动更新。",
            _ => "启动时会自动检查新版本。",
        };
        CheckUpdateButton.IsEnabled = state is not (UpdateState.Checking or UpdateState.NotInstalled);
        ViewUpdateButton.Visibility = state == UpdateState.Available ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnCheckUpdateClick(object sender, RoutedEventArgs e)
    {
        if (await UpdateService.CheckAsync() is { } offer && IsLoaded)
        {
            UpdateDialog.Show(this, offer);
        }
    }

    private void OnViewUpdateClick(object sender, RoutedEventArgs e)
    {
        if (UpdateService.Offer is { } offer)
        {
            UpdateDialog.Show(this, offer);
        }
    }

    #endregion
}
