using System.Runtime.InteropServices;
using BiliNative.App.Controls;
using BiliNative.App.Navigation;
using BiliNative.App.Services;
using BiliNative.Download;
using BiliNative.Network.Cdn;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Windows.Storage.Pickers;
using Windows.System;

namespace BiliNative.App.Pages;

public sealed partial class SettingsPage : Page
{
    /// <summary>Navigation parameter: opens the 字幕与翻译 tab.</summary>
    public const string SubtitlesParameter = "subtitles";

    private const int GeneralTab = 0;
    private const int PlaybackTab = 1;
    private const int SubtitlesTab = 2;

    private static readonly IReadOnlyDictionary<string, CdnHostHealth> NoHealth = new Dictionary<string, CdnHostHealth>();

    private static readonly (CdnRefreshPolicy Policy, string Text)[] RefreshPolicies =
    [
        (CdnRefreshPolicy.Frequent, "频繁（30 分钟）"),
        (CdnRefreshPolicy.Balanced, "均衡（90 分钟，推荐）"),
        (CdnRefreshPolicy.Economy, "省流（6 小时）"),
    ];

    private readonly CdnSettings _cdn = AppSettings.Current.Cdn;
    private readonly DownloadSettings _download = AppSettings.Current.Download;
    private IReadOnlyDictionary<string, CdnHostHealth> _health = NoHealth;
    private CdnAutoBest? _autoBest;
    private bool _syncingUi;

    public SettingsPage()
    {
        InitializeComponent();

        var pinnedMenu = new BiliMenu(PinnedButton, MenuTrigger.Click, PinnedMenuItems, 460, MenuStyle.Select);
        pinnedMenu.OpenChanged += open => VisualStateManager.GoToState(PinnedButton, open ? "Open" : "Closed", true);
        var policyMenu = new BiliMenu(PolicyButton, MenuTrigger.Click, PolicyMenuItems, 240, MenuStyle.Select);
        policyMenu.OpenChanged += open => VisualStateManager.GoToState(PolicyButton, open ? "Open" : "Closed", true);

        SyncModeUi();
        PolicyButton.Content = RefreshPolicies.First(p => p.Policy == _cdn.RefreshPolicyValue).Text;
        RebuildHostRows();
        RebuildCustomRows();
        SyncDownloadUi();
        ConfirmLinksCheck.IsChecked = AppSettings.Current.ConfirmExternalLinks;
        VersionText.Text = $"BiliNative {UpdateService.CurrentVersion}";
        SyncUpdateUi();

        SectionTabs.SetItems(["基础设置", "播放与画质", "字幕与翻译"]);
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
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        App.Cdn.BenchmarkCompleted += OnBenchmarkCompleted;
        ActualThemeChanged += OnActualThemeChanged;
        UpdateService.StateChanged += OnUpdateStateChanged;
        SyncUpdateUi();
        _ = RefreshHealthAsync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        App.Cdn.BenchmarkCompleted -= OnBenchmarkCompleted;
        ActualThemeChanged -= OnActualThemeChanged;
        UpdateService.StateChanged -= OnUpdateStateChanged;
    }

    private void OnBenchmarkCompleted(object? sender, CdnBenchmarkSnapshot e)
        => DispatcherQueue.TryEnqueue(() => _ = RefreshHealthAsync());

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        RebuildHostRows();
        RebuildCustomRows();
    }

    private async Task RefreshHealthAsync()
    {
        var health = await App.Cdn.GetHostHealthAsync();
        var best = await App.Cdn.GetAutoBestAsync();
        if (!IsLoaded)
        {
            return;
        }

        _health = health;
        _autoBest = best;
        RebuildHostRows();
        UpdatePinnedButton();
    }

    #endregion

    #region Mode

    private void OnModeChecked(object sender, RoutedEventArgs e)
    {
        if (_syncingUi)
        {
            return;
        }

        var mode = ((RadioButton)sender).Tag switch
        {
            "pinned" => CdnMode.Pinned,
            "off" => CdnMode.Off,
            _ => CdnMode.Auto,
        };
        _cdn.ModeValue = mode;
        if (mode == CdnMode.Pinned)
        {
            EnsurePinnedHost();
        }

        SyncModeUi();
        Apply();
    }

    private void SyncModeUi()
    {
        _syncingUi = true;
        var mode = _cdn.ModeValue;
        ModeAutoRadio.IsChecked = mode == CdnMode.Auto;
        ModePinnedRadio.IsChecked = mode == CdnMode.Pinned;
        ModeOffRadio.IsChecked = mode == CdnMode.Off;
        _syncingUi = false;

        ModeDescription.Text = mode switch
        {
            CdnMode.Pinned => "总是使用所选节点。",
            CdnMode.Off => "直接使用接口下发的地址。",
            _ => "按实测速度选择最快节点，卡顿时自动切换。",
        };
        PinnedRow.Visibility = mode == CdnMode.Pinned ? Visibility.Visible : Visibility.Collapsed;
        UpdatePinnedButton();
    }

    private void EnsurePinnedHost()
    {
        if (CdnUrl.NormalizeHost(_cdn.PinnedHost) is not null)
        {
            return;
        }

        var preferred = _autoBest?.Host;
        _cdn.PinnedHost = preferred is not null && CdnUrl.IsRewriteTarget(preferred)
            ? preferred
            : App.Cdn.Options.BuiltinHosts.FirstOrDefault(h => !_cdn.DisabledHosts.Contains(h.Host))?.Host
                ?? App.Cdn.Options.BuiltinHosts.FirstOrDefault()?.Host;
    }

    private void UpdatePinnedButton()
        => PinnedButton.Content = _cdn.PinnedHost is { } host ? HostLabel(host) : "请选择节点";

    private IReadOnlyList<BiliMenuItem> PinnedMenuItems()
    {
        var items = new List<BiliMenuItem>();
        foreach (var host in AllHosts())
        {
            var selected = string.Equals(host, _cdn.PinnedHost, StringComparison.Ordinal);
            var captured = host;
            items.Add(new BiliMenuItem(
                $"{HostLabel(host)}  ·  {SpeedSummary(host)}",
                () => OnPinnedSelected(captured),
                IsSelected: selected));
        }

        return items;
    }

    private void OnPinnedSelected(string host)
    {
        _cdn.PinnedHost = host;
        UpdatePinnedButton();
        Apply();
    }

    private string SpeedSummary(string host)
        => _health.TryGetValue(host, out var health) && health.Mbps is { } mbps
            ? health.TtfbMs is { } ttfb ? $"{mbps:F1} Mbps / {ttfb:F0} ms" : $"{mbps:F1} Mbps"
            : "未测速";

    #endregion

    #region Refresh policy

    private IReadOnlyList<BiliMenuItem> PolicyMenuItems()
        => RefreshPolicies
            .Select(p => new BiliMenuItem(
                p.Text,
                () =>
                {
                    _cdn.RefreshPolicyValue = p.Policy;
                    PolicyButton.Content = p.Text;
                    Apply();
                },
                IsSelected: p.Policy == _cdn.RefreshPolicyValue))
            .ToList();

    #endregion

    #region Benchmark results

    private async void OnRetestClick(object sender, RoutedEventArgs e)
    {
        await App.Cdn.ForgetAutoBestAsync();
        _autoBest = null;
        RebuildHostRows();
        BiliToast.Show(this, "将在下次播放时重新测速");
    }

    private void RebuildHostRows()
    {
        HostRows.Children.Clear();
        var order = AllHosts();
        var hosts = order
            .Select((host, index) => (host, index))
            .OrderByDescending(x => _health.TryGetValue(x.host, out var h) ? h.Mbps ?? -1 : -1)
            .ThenBy(x => x.index)
            .Select(x => x.host);
        foreach (var host in hosts)
        {
            HostRows.Children.Add(BuildHostRow(host));
        }
    }

    private FrameworkElement BuildHostRow(string host)
    {
        _health.TryGetValue(host, out var health);
        var disabled = _cdn.DisabledHosts.Contains(host);
        var label = BuiltinLabel(host);

        var name = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        name.Children.Add(new TextBlock
        {
            Text = label ?? host,
            FontSize = 14,
            Foreground = Brush("Text1Brush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        if (label is not null)
        {
            name.Children.Add(new TextBlock
            {
                Text = host,
                FontSize = 12,
                Foreground = Brush("Text3Brush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }

        var speed = Cell(health?.Mbps is { } mbps ? $"{mbps:F1} Mbps" : "—", "Text1Brush");
        var ttfb = Cell(health?.TtfbMs is { } ms ? $"{ms:F0} ms" : "—", "Text2Brush");
        var tested = Cell(health?.LastTestedAt is { } at ? RelativeTime(at) : "未测速", "Text2Brush");

        var status = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (_autoBest is { } best && string.Equals(best.Host, host, StringComparison.Ordinal))
        {
            status.Children.Add(new Border
            {
                Height = 18,
                Padding = new Thickness(4, 0, 4, 0),
                Background = Brush("BrandPinkBrush"),
                CornerRadius = new CornerRadius(2),
                Child = new TextBlock
                {
                    Text = "当前",
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = Brush("TextWhiteBrush"),
                },
            });
        }

        if (disabled)
        {
            status.Children.Add(StatusText("已禁用"));
        }

        if (health is { Failures: > 0 })
        {
            status.Children.Add(StatusText($"失败 {health.Failures}"));
        }

        if (health is { PlaybackFailures: > 0 })
        {
            status.Children.Add(StatusText($"卡顿 {health.PlaybackFailures}"));
        }

        var toggle = LinkButton(disabled ? "启用" : "禁用", () => OnToggleDisabled(host));

        var row = new Grid { Padding = new Thickness(12, 10, 12, 10), ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foreach (var width in new[] { 84, 72, 96, 120, 48 })
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
        }

        AddCell(row, name, 0);
        AddCell(row, speed, 1);
        AddCell(row, ttfb, 2);
        AddCell(row, tested, 3);
        AddCell(row, status, 4);
        AddCell(row, toggle, 5);
        if (disabled)
        {
            name.Opacity = speed.Opacity = ttfb.Opacity = tested.Opacity = 0.5;
        }

        return new StackPanel
        {
            Children =
            {
                row,
                new Border { Height = 1, Background = Brush("LineLightBrush") },
            },
        };
    }

    private void OnToggleDisabled(string host)
    {
        if (!_cdn.DisabledHosts.Remove(host))
        {
            _cdn.DisabledHosts.Add(host);
        }

        RebuildHostRows();
        Apply();
    }

    private static void AddCell(Grid row, FrameworkElement cell, int column)
    {
        Grid.SetColumn(cell, column);
        row.Children.Add(cell);
    }

    private TextBlock Cell(string text, string brush) => new()
    {
        Text = text,
        FontSize = 14,
        VerticalAlignment = VerticalAlignment.Center,
        Foreground = Brush(brush),
    };

    private TextBlock StatusText(string text) => new()
    {
        Text = text,
        FontSize = 12,
        VerticalAlignment = VerticalAlignment.Center,
        Foreground = Brush("Text3Brush"),
    };

    private Button LinkButton(string text, Action click)
    {
        var button = new Button
        {
            Style = (Style)Application.Current.Resources["BiliBareButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Content = new TextBlock { Text = text, FontSize = 14, Foreground = Brush("Text2Brush") },
        };
        button.Click += (_, _) => click();
        button.PointerEntered += (_, _) => ((TextBlock)button.Content).Foreground = Brush("BrandPinkBrush");
        button.PointerExited += (_, _) => ((TextBlock)button.Content).Foreground = Brush("Text2Brush");
        return button;
    }

    private static string RelativeTime(DateTimeOffset at)
    {
        var elapsed = DateTimeOffset.UtcNow - at;
        if (elapsed < TimeSpan.FromMinutes(1))
        {
            return "刚刚";
        }

        if (elapsed < TimeSpan.FromHours(1))
        {
            return $"{(int)elapsed.TotalMinutes} 分钟前";
        }

        return elapsed < TimeSpan.FromDays(1) ? $"{(int)elapsed.TotalHours} 小时前" : $"{(int)elapsed.TotalDays} 天前";
    }

    #endregion

    #region Custom hosts

    private void OnCustomHostKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            AddCustomHost();
        }
    }

    private void OnAddCustomClick(object sender, RoutedEventArgs e) => AddCustomHost();

    private void AddCustomHost()
    {
        var host = CdnUrl.NormalizeHost(CustomHostBox.Text);
        if (host is null || !CdnUrl.IsRewriteTarget(host))
        {
            BiliToast.Show(this, "仅支持 *.bilivideo.com 节点");
            return;
        }

        if (AllHosts().Contains(host))
        {
            BiliToast.Show(this, "该节点已存在");
            return;
        }

        _cdn.CustomHosts.Add(host);
        CustomHostBox.Text = string.Empty;
        RebuildHostRows();
        RebuildCustomRows();
        Apply();
    }

    private void RemoveCustomHost(string host)
    {
        _cdn.CustomHosts.Remove(host);
        _cdn.DisabledHosts.Remove(host);
        if (string.Equals(_cdn.PinnedHost, host, StringComparison.Ordinal))
        {
            _cdn.PinnedHost = null;
            if (_cdn.ModeValue == CdnMode.Pinned)
            {
                EnsurePinnedHost();
            }
        }

        UpdatePinnedButton();
        RebuildHostRows();
        RebuildCustomRows();
        Apply();
    }

    private void RebuildCustomRows()
    {
        CustomRows.Children.Clear();
        foreach (var host in _cdn.CustomHosts)
        {
            var captured = host;
            var row = new Grid { Height = 36, ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock
            {
                Text = host,
                FontSize = 14,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = Brush("Text1Brush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var remove = LinkButton("删除", () => RemoveCustomHost(captured));
            Grid.SetColumn(remove, 1);
            row.Children.Add(remove);
            CustomRows.Children.Add(row);
        }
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

    #region Helpers

    private List<string> AllHosts()
    {
        var hosts = new List<string>();
        void Add(string? host)
        {
            if (host is not null && !hosts.Contains(host))
            {
                hosts.Add(host);
            }
        }

        foreach (var builtin in App.Cdn.Options.BuiltinHosts)
        {
            Add(builtin.Host);
        }

        foreach (var custom in _cdn.CustomHosts)
        {
            Add(custom);
        }

        foreach (var known in _health.Keys)
        {
            Add(known);
        }

        Add(_cdn.PinnedHost);
        return hosts;
    }

    private static string? BuiltinLabel(string host)
        => App.Cdn.Options.BuiltinHosts.FirstOrDefault(h => string.Equals(h.Host, host, StringComparison.Ordinal))?.Label;

    private static string HostLabel(string host)
        => BuiltinLabel(host) is { } label ? $"{label} · {host}" : host;

    private Microsoft.UI.Xaml.Media.Brush Brush(string key) => ThemeBrushes.Get(this, key);

    /// <summary>Persists the settings and applies them to the shared optimizer immediately.</summary>
    private void Apply()
    {
        AppSettings.Current.Save();
        App.Cdn.Options = _cdn.ApplyTo(App.Cdn.Options);
    }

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
