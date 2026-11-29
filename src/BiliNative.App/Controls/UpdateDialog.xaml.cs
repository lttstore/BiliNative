using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using BiliNative.App.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Ellipse = Microsoft.UI.Xaml.Shapes.Ellipse;

namespace BiliNative.App.Controls;

/// <summary>
/// Prompt for a newer release: its notes, then the download and the hand-over to Velopack, which installs it while
/// the app is closed and starts it again. Leaving the prompt before the installation starts deletes whatever was
/// downloaded, so each attempt downloads from the beginning.
/// </summary>
public sealed partial class UpdateDialog : UserControl
{
    private enum Phase
    {
        Offer,
        Downloading,
        Preparing,
        Restarting,
        DownloadFailed,
        InstallFailed,
    }

    private const double ExpandedHeight = 580;
    private const double WindowMargin = 48;

    /// <summary>How long "即将重启" shows before the app exits for the installation.</summary>
    private static readonly TimeSpan RestartDelay = TimeSpan.FromSeconds(1.2);

    /// <summary>The download speed averages over this much of the latest progress.</summary>
    private static readonly TimeSpan RateWindow = TimeSpan.FromSeconds(3);

    private static bool _isOpen;

    private readonly UpdateOffer _offer;
    private readonly InstallFailure? _failure;
    private readonly Stopwatch _clock = new();
    private readonly Queue<(TimeSpan At, long Bytes)> _samples = new();
    private DispatcherQueueTimer? _rateTimer;
    private CancellationTokenSource? _download;
    private Task _downloadRun = Task.CompletedTask;
    private Phase _phase;
    private bool _expanded;
    private bool _notesBuilt;
    private double _downloadFraction;
    private double _installFraction;
    private long _receivedBytes;
    private Popup? _popup;
    private XamlRoot? _root;
    private FrameworkElement? _themeSource;

    private UpdateDialog(UpdateOffer offer, InstallFailure? failure)
    {
        _offer = offer;
        _failure = failure;
        InitializeComponent();
        NewVersionText.Text = "v" + offer.Version;
        CurrentVersionText.Text = "当前版本 v" + UpdateService.CurrentVersion;
        HighlightsHeader.Text = offer.Notes.HighlightsMarked ? ReleaseNotes.HighlightsTitle : "更新内容";
        NotesToggleButton.Visibility = offer.Notes.HasMore ? Visibility.Visible : Visibility.Collapsed;
        NotesScroller.ViewChanged += (_, _) => SyncActionBarLine();
        NotesScroller.SizeChanged += (_, _) => SyncActionBarLine();
    }

    /// <summary>
    /// At launch: reports an installation the previous session started that did not take effect, otherwise offers
    /// a newer release when there is one. Waits for <paramref name="ready"/> (the splash) before showing.
    /// </summary>
    public static async Task PromptAtLaunchAsync(Func<FrameworkElement?> anchor, Task ready)
    {
        var failure = UpdateService.TakeInstallFailure();
        var offer = await UpdateService.CheckAsync();
        if (offer is null)
        {
            if (failure is not null)
            {
                // Nothing to retry with until the release feed can be read again
                UpdateService.DiscardDownloads();
            }
            return;
        }
        await ready;
        if (anchor() is { XamlRoot: not null } element)
        {
            Show(element, offer, failure);
        }
    }

    /// <summary>Shows the prompt for <paramref name="offer"/>, unless one is already open.</summary>
    public static void Show(FrameworkElement anchor, UpdateOffer offer, InstallFailure? failure = null)
    {
        if (_isOpen)
        {
            return;
        }
        _isOpen = true;
        new UpdateDialog(offer, failure).Open(anchor);
    }

    private void Open(FrameworkElement anchor)
    {
        _root = anchor.XamlRoot;
        _themeSource = anchor;
        RequestedTheme = anchor.ActualTheme;
        BuildHighlights();
        if (_failure is { } failure)
        {
            ShowFailure(Phase.InstallFailed, failure.Detail);
        }
        else
        {
            SetPhase(Phase.Offer);
        }
        SizeToRoot();

        _popup = new Popup { XamlRoot = _root, Child = this };
        _root.Changed += OnRootChanged;
        _popup.IsOpen = true;
        ModalLayer.NotifyOpened(_root);
        Focus(FocusState.Programmatic);
    }

    private void Close()
    {
        if (_popup is null)
        {
            return;
        }
        _download?.Cancel();
        StopRateTimer();
        _popup.IsOpen = false;
        _popup.Child = null;
        _popup = null;
        if (_root is not null)
        {
            _root.Changed -= OnRootChanged;
            ModalLayer.NotifyClosed(_root);
        }
        _isOpen = false;

        // A canceled download cleans up after itself; this covers a release left from a failed installation
        var running = _downloadRun;
        _ = Task.Run(async () =>
        {
            await running.ConfigureAwait(false);
            UpdateService.DiscardDownloads();
        });
    }

    #region Phases

    private void SetPhase(Phase phase)
    {
        _phase = phase;
        TitleText.Text = phase switch
        {
            Phase.Offer => "发现新版本",
            Phase.Downloading => "正在下载新版本",
            Phase.Preparing => "正在准备安装",
            Phase.Restarting => "准备就绪，正在重启",
            Phase.DownloadFailed => "下载失败",
            _ => "安装失败",
        };
        var failed = phase is Phase.DownloadFailed or Phase.InstallFailed;
        TitleText.Foreground = Brush(failed ? "StressRedBrush" : "Text1Brush");
        ErrorPanel.Visibility = failed ? Visibility.Visible : Visibility.Collapsed;

        var choosing = phase is Phase.Offer || failed;
        ChoicePanel.Visibility = choosing ? Visibility.Visible : Visibility.Collapsed;
        DownloadPanel.Visibility = phase == Phase.Downloading ? Visibility.Visible : Visibility.Collapsed;
        InstallPanel.Visibility = phase is Phase.Preparing or Phase.Restarting ? Visibility.Visible : Visibility.Collapsed;
        CloseButton.Visibility = phase is Phase.Preparing or Phase.Restarting ? Visibility.Collapsed : Visibility.Visible;
        SecondaryButton.Content = phase == Phase.InstallFailed ? "打开日志" : "稍后";
        PrimaryButton.Content = phase switch
        {
            Phase.DownloadFailed => "重新下载",
            Phase.InstallFailed => "重试安装",
            _ => "下载更新",
        };
        if (phase != Phase.Downloading)
        {
            SetCancelShown(false);
        }
        SyncInstallUi();
    }

    private void ShowFailure(Phase phase, string? detail)
    {
        if (phase == Phase.InstallFailed)
        {
            ErrorTitleText.Text = $"新版本没有装上，仍在使用 v{UpdateService.CurrentVersion}";
            ErrorMessageText.Text = "安装过程中出现错误，应用保持原来的版本。可以重试安装，或打开日志查看原因。";
            ErrorDetailText.Text = string.IsNullOrEmpty(detail) ? UpdateService.VelopackLogPath : detail;
        }
        else
        {
            ErrorTitleText.Text = "更新包没有下载完成";
            ErrorMessageText.Text = "网络连接中断或更新包校验未通过，已下载的部分已删除。";
            ErrorDetailText.Text = detail ?? "";
        }
        ErrorDetailText.Visibility = string.IsNullOrEmpty(ErrorDetailText.Text) ? Visibility.Collapsed : Visibility.Visible;
        SetPhase(phase);
    }

    private async void StartDownload()
    {
        // A canceled run may still be removing its files; the next one waits so they do not collide
        PrimaryButton.IsEnabled = false;
        await _downloadRun;
        PrimaryButton.IsEnabled = true;
        if (_popup is null)
        {
            return;
        }

        var cancel = new CancellationTokenSource();
        _download = cancel;
        _downloadFraction = 0;
        _receivedBytes = 0;
        _installFraction = 0;
        _samples.Clear();
        _samples.Enqueue((TimeSpan.Zero, 0));
        _clock.Restart();
        SetPhase(Phase.Downloading);
        SyncDownloadUi();
        StartRateTimer();

        var run = UpdateService.DownloadAsync(
            _offer,
            progress => DispatcherQueue.TryEnqueue(() => OnProgress(cancel, progress)),
            cancel.Token);
        _downloadRun = run.ContinueWith(_ => { }, TaskScheduler.Default);
        try
        {
            await run;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            if (_download == cancel && _popup is not null)
            {
                StopRateTimer();
                ShowFailure(Phase.DownloadFailed, ex.Message);
            }
            return;
        }
        finally
        {
            if (_download == cancel)
            {
                _download = null;
            }
            cancel.Dispose();
        }

        if (_popup is null)
        {
            return;
        }
        StopRateTimer();
        _installFraction = 1;
        SetPhase(Phase.Restarting);
        await Task.Delay(RestartDelay);
        try
        {
            UpdateService.InstallAndRestart(_offer);
        }
        catch (Exception ex)
        {
            AppLog.Write("update", "starting the installation failed: " + ex.Message);
            ShowFailure(Phase.InstallFailed, ex.Message);
        }
    }

    private void CancelDownload()
    {
        _download?.Cancel();
        _download = null;
        StopRateTimer();
        SetPhase(Phase.Offer);
    }

    private void OnProgress(CancellationTokenSource run, UpdateProgress progress)
    {
        if (_download != run || _phase is not (Phase.Downloading or Phase.Preparing))
        {
            return;
        }
        if (progress.Stage == UpdateStage.Preparing)
        {
            if (_phase == Phase.Downloading)
            {
                StopRateTimer();
                SetPhase(Phase.Preparing);
            }
            _installFraction = progress.Fraction;
            SyncInstallUi();
            return;
        }
        _downloadFraction = progress.Fraction;
        _receivedBytes = progress.ReceivedBytes;
        _samples.Enqueue((_clock.Elapsed, _receivedBytes));
        SyncDownloadUi();
    }

    #endregion

    #region Progress display

    private void SyncDownloadUi()
    {
        var percent = (int)Math.Round(_downloadFraction * 100);
        DownloadStatusText.Text = _downloadFraction >= 1 ? "正在校验更新包" : $"正在下载 {percent}%";
        var rate = BytesPerSecond();
        var rateText = rate is { } r ? $"{FormatMegabytes(r)} MB/s" : "— MB/s";
        DownloadRateText.Text = $"{rateText} · {FormatMegabytes(_receivedBytes)} / {FormatMegabytes(_offer.DownloadBytes)} MB";
        SetFill(DownloadFill, DownloadTrack, _downloadFraction);
    }

    private void SyncInstallUi()
    {
        if (_phase == Phase.Restarting)
        {
            InstallStepText.Text = "即将重启 BiliNative";
            InstallHintText.Text = "应用将自动重新打开";
        }
        else
        {
            InstallStepText.Text = _offer.UsesDeltas ? "正在合成新版本文件" : "正在校验更新包";
            InstallHintText.Text = "请勿关闭 BiliNative";
        }
        SetFill(InstallFill, InstallTrack, _installFraction);
    }

    private static void SetFill(Border fill, Border track, double fraction)
        => fill.Width = track.ActualWidth * Math.Clamp(fraction, 0, 1);

    private void OnTrackSizeChanged(object sender, SizeChangedEventArgs e)
    {
        SetFill(DownloadFill, DownloadTrack, _downloadFraction);
        SetFill(InstallFill, InstallTrack, _installFraction);
    }

    /// <summary>
    /// Speed since the last progress sample before <see cref="RateWindow"/>; it falls as soon as progress stalls,
    /// as the time keeps growing while the bytes do not.
    /// </summary>
    private double? BytesPerSecond()
    {
        var now = _clock.Elapsed;
        if (now < TimeSpan.FromSeconds(0.5))
        {
            return null;
        }
        while (_samples.Count > 1 && now - _samples.ElementAt(1).At > RateWindow)
        {
            _samples.Dequeue();
        }
        var (at, bytes) = _samples.Peek();
        var seconds = (now - at).TotalSeconds;
        return seconds > 0 ? Math.Max(0, (_receivedBytes - bytes) / seconds) : null;
    }

    private static string FormatMegabytes(double bytes)
        => (bytes / (1024 * 1024)).ToString("0.0", CultureInfo.InvariantCulture);

    private void StartRateTimer()
    {
        _rateTimer ??= CreateRateTimer();
        _rateTimer.Start();
    }

    private DispatcherQueueTimer CreateRateTimer()
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(500);
        timer.Tick += (_, _) => SyncDownloadUi();
        return timer;
    }

    private void StopRateTimer() => _rateTimer?.Stop();

    #endregion

    #region Cancel button reveal

    private void SetCancelShown(bool shown)
    {
        DownloadProgressPanel.Opacity = shown ? 0 : 1;
        DownloadProgressPanel.Translation = shown ? new Vector3(0, -6, 0) : Vector3.Zero;
        CancelDownloadButton.Opacity = shown ? 1 : 0;
        CancelDownloadButton.Scale = shown ? Vector3.One : new Vector3(0.94f, 0.94f, 1);
        CancelDownloadButton.IsHitTestVisible = shown;
    }

    private void OnDownloadPanelPointerEntered(object sender, PointerRoutedEventArgs e) => SetCancelShown(true);

    private void OnDownloadPanelPointerExited(object sender, PointerRoutedEventArgs e)
        => SetCancelShown(CancelDownloadButton.FocusState == FocusState.Keyboard);

    private void OnCancelDownloadFocusChanged(object sender, RoutedEventArgs e)
        => SetCancelShown(CancelDownloadButton.FocusState == FocusState.Keyboard);

    private void OnCancelDownloadSizeChanged(object sender, SizeChangedEventArgs e)
        => CancelDownloadButton.CenterPoint = new Vector3((float)e.NewSize.Width / 2, (float)e.NewSize.Height / 2, 0);

    #endregion

    #region Notes

    private void BuildHighlights()
    {
        var highlights = _offer.Notes.Highlights;
        if (highlights.Count == 0)
        {
            HighlightsHeader.Visibility = Visibility.Collapsed;
            HighlightsList.Children.Add(new TextBlock
            {
                Text = "这个版本没有附带更新说明。",
                FontSize = 14,
                Foreground = Brush("Text2Brush"),
            });
            return;
        }
        foreach (var item in highlights)
        {
            HighlightsList.Children.Add(Entry(item, 6, 14, 22, "BrandPinkBrush", "Text1Brush"));
        }
    }

    private void BuildAllNotes()
    {
        foreach (var section in _offer.Notes.Sections)
        {
            var group = new StackPanel { Spacing = 6 };
            if (section.Title.Length > 0)
            {
                group.Children.Add(new TextBlock
                {
                    Text = section.Title,
                    FontSize = 13,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = Brush("Text1Brush"),
                });
            }
            foreach (var item in section.Items)
            {
                group.Children.Add(Entry(item, 4, 13, 21, "GraphMediumBrush", "Text2Brush"));
            }
            AllNotesPanel.Children.Add(group);
        }
    }

    /// <summary>A note entry: a round bullet centred on the first line, then the wrapping text.</summary>
    private Grid Entry(string text, double dot, double fontSize, double lineHeight, string dotBrush, string textBrush)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(new Ellipse
        {
            Width = dot,
            Height = dot,
            Margin = new Thickness(0, (lineHeight - dot) / 2, 0, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Fill = Brush(dotBrush),
        });
        var label = new TextBlock
        {
            Text = text,
            FontSize = fontSize,
            LineHeight = lineHeight,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brush(textBrush),
        };
        Grid.SetColumn(label, 1);
        grid.Children.Add(label);
        return grid;
    }

    private void OnNotesToggleClick(object sender, RoutedEventArgs e)
    {
        _expanded = !_expanded;
        if (_expanded && !_notesBuilt)
        {
            _notesBuilt = true;
            BuildAllNotes();
        }
        AllNotesPanel.Visibility = _expanded ? Visibility.Visible : Visibility.Collapsed;
        NotesToggleText.Text = _expanded ? "收起" : "展开全部更新内容";
        NotesToggleChevron.Rotation = _expanded ? 180 : 0;
        SizeToRoot();
    }

    #endregion

    #region Layout

    private void SizeToRoot()
    {
        if (_root is null)
        {
            return;
        }
        Width = _root.Size.Width;
        Height = _root.Size.Height;
        var available = Math.Max(0, _root.Size.Height - WindowMargin);
        Card.MaxHeight = available;
        Card.Height = _expanded ? Math.Min(ExpandedHeight, available) : double.NaN;
    }

    /// <summary>The action bar gets its top line while notes scroll beneath it.</summary>
    private void SyncActionBarLine()
    {
        var scrolls = NotesScroller.ScrollableHeight > 0;
        ActionBar.BorderThickness = new Thickness(0, scrolls ? 1 : 0, 0, 0);
    }

    private void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => SizeToRoot();

    private Brush Brush(string key) => ThemeBrushes.Get(_themeSource ?? this, key);

    #endregion

    #region Input

    private void OnPrimaryClick(object sender, RoutedEventArgs e) => StartDownload();

    private void OnSecondaryClick(object sender, RoutedEventArgs e)
    {
        if (_phase == Phase.InstallFailed)
        {
            OpenLog();
            return;
        }
        Close();
    }

    private void OnCancelDownloadClick(object sender, RoutedEventArgs e) => CancelDownload();

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape && _phase is not (Phase.Preparing or Phase.Restarting))
        {
            Close();
            e.Handled = true;
        }
    }

    private static void OpenLog()
    {
        var path = UpdateService.VelopackLogPath;
        try
        {
            Process.Start(new ProcessStartInfo(File.Exists(path) ? path : Path.GetDirectoryName(path)!) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Write("update", "opening the log failed: " + ex.Message);
        }
    }

    #endregion
}
