using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Numerics;
using BiliNative.App.Models;
using BiliNative.App.Navigation;
using BiliNative.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace BiliNative.App.Controls;

/// <summary>
/// Card of the download grids (`download-item`): a downloaded video, a collection, a downloading task,
/// or an item inside a collection. Visuals are driven from code to keep the realized tree cheap.
/// </summary>
public sealed partial class DownloadItemCard : UserControl
{
    public static readonly DependencyProperty EntryProperty = DependencyProperty.Register(
        nameof(Entry), typeof(DownloadEntry), typeof(DownloadItemCard), new PropertyMetadata(null, OnEntryChanged));

    public static readonly DependencyProperty IsDownloadingProperty = DependencyProperty.Register(
        nameof(IsDownloading), typeof(bool), typeof(DownloadItemCard), new PropertyMetadata(false, OnEntryChanged));

    public static readonly DependencyProperty OwnerGroupProperty = DependencyProperty.Register(
        nameof(OwnerGroup), typeof(DownloadGroup), typeof(DownloadItemCard), new PropertyMetadata(null));

    private static readonly TimeSpan ControlDebounce = TimeSpan.FromMilliseconds(400);

    private readonly BiliMenu _menu;
    private DownloadEntry? _watchedEntry;
    private DateTime _lastControl = DateTime.MinValue;

    public DownloadItemCard()
    {
        InitializeComponent();
        ScaleWrapper.ScaleTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(200) };
        HoverLayer.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(200) };
        ProgressFill.ScaleTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(700) };
        ScaleWrapper.SizeChanged += (_, e) => ScaleWrapper.CenterPoint = new Vector3((float)e.NewSize.Width / 2, (float)e.NewSize.Height / 2, 0);
        _menu = new BiliMenu(MoreButton, MenuTrigger.Click, BuildMenu, 142);
        Loaded += (_, _) => { WatchEntry(); Refresh(); };
        Unloaded += (_, _) => UnwatchEntry();
    }

    public DownloadEntry? Entry
    {
        get => (DownloadEntry?)GetValue(EntryProperty);
        set => SetValue(EntryProperty, value);
    }

    /// <summary>True for the 正在缓存 layout: status text, progress bar and the hover control layer.</summary>
    public bool IsDownloading
    {
        get => (bool)GetValue(IsDownloadingProperty);
        set => SetValue(IsDownloadingProperty, value);
    }

    /// <summary>Set when the card shows an item of a collection (delete removes the item, not the group).</summary>
    public DownloadGroup? OwnerGroup
    {
        get => (DownloadGroup?)GetValue(OwnerGroupProperty);
        set => SetValue(OwnerGroupProperty, value);
    }

    private DownloadGroup? Group => Entry as DownloadGroup;

    /// <summary>The task whose state the card shows: the entry itself, or the only item of a single-video group.</summary>
    private DownloadTask? StateTask => Entry as DownloadTask ?? (Group is { Items.Count: 1 } g ? g.Items[0] : null);

    private static void OnEntryChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var card = (DownloadItemCard)d;
        card.UnwatchEntry();
        if (card.IsLoaded)
        {
            card.WatchEntry();
        }
        card.Refresh();
    }

    /// <summary>Follows the entry while loaded: task progress and state, and a group's size and items.</summary>
    private void WatchEntry()
    {
        if (_watchedEntry is not null || Entry is not { } entry)
        {
            return;
        }
        _watchedEntry = entry;
        entry.PropertyChanged += OnEntryPropertyChanged;
        if (entry is DownloadGroup group)
        {
            group.Items.CollectionChanged += OnGroupItemsChanged;
        }
    }

    private void UnwatchEntry()
    {
        if (_watchedEntry is null)
        {
            return;
        }
        _watchedEntry.PropertyChanged -= OnEntryPropertyChanged;
        if (_watchedEntry is DownloadGroup group)
        {
            group.Items.CollectionChanged -= OnGroupItemsChanged;
        }
        _watchedEntry = null;
    }

    private void OnEntryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DownloadEntry.TotalSize))
        {
            RefreshInfo();
        }
        RefreshState();
    }

    private void OnGroupItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) => RefreshInfo();

    private void Refresh()
    {
        if (Entry is not { } entry)
        {
            return;
        }

        var downloading = IsDownloading;
        TitleText.Text = entry.Title;
        HoverLayer.Visibility = downloading ? Visibility.Visible : Visibility.Collapsed;
        UpRow.Visibility = downloading ? Visibility.Collapsed : Visibility.Visible;
        DownloadingInfo.Visibility = downloading ? Visibility.Visible : Visibility.Collapsed;
        SetHover(false);

        SetCover(entry.CoverUri);

        var badge = entry.BadgeText;
        BadgeText.Text = badge ?? "";
        BadgeHost.Visibility = string.IsNullOrEmpty(badge) ? Visibility.Collapsed : Visibility.Visible;
        AudioBadge.Visibility = entry.Kind == MediaKind.AudioOnly ? Visibility.Visible : Visibility.Collapsed;

        // The UP row keeps its height when hidden so all cards of a grid share one height.
        var showUp = !downloading && !string.IsNullOrEmpty(entry.UpName) && entry.BadgeText is null;
        UpRow.Opacity = showUp ? 1 : 0;
        UpRow.IsHitTestVisible = showUp;
        UpText.Text = entry.UpName ?? "";

        RefreshInfo();
        RefreshState();
    }

    /// <summary>Collection stack and the cover info line (size, duration or item count).</summary>
    private void RefreshInfo()
    {
        if (Entry is not { } entry)
        {
            return;
        }
        var collection = Group is { IsCollection: true };
        CollectionStack.Visibility = collection ? Visibility.Visible : Visibility.Collapsed;
        SizeInfo.Visibility = entry.TotalSize > 0 ? Visibility.Visible : Visibility.Collapsed;
        SizeText.Text = DownloadFormat.Size(entry.TotalSize);
        DurationText.Text = collection
            ? $"{Group!.Items.Count}个内容"
            : DownloadFormat.Duration(StateTask?.DurationSeconds ?? entry.DurationSeconds);
    }

    private void RefreshState()
    {
        if (!IsDownloading || Entry is not DownloadTask task)
        {
            return;
        }
        StatusText.Text = task.StatusText;
        ControlText.Text = task.ControlButtonText;
        ControlButton.Visibility = string.IsNullOrEmpty(task.ControlButtonText) ? Visibility.Collapsed : Visibility.Visible;
        ProgressFill.Scale = new Vector3((float)(task.Progress / 100), 1, 1);
    }

    private void SetCover(string? uri)
    {
        if (string.IsNullOrEmpty(uri))
        {
            CoverImage.Fill = null;
            return;
        }
        var image = new BitmapImage { DecodePixelWidth = 480, DecodePixelType = DecodePixelType.Logical };
        image.UriSource = new Uri(uri);
        CoverImage.Fill = new ImageBrush { ImageSource = image, Stretch = Stretch.UniformToFill };
    }

    #region Hover

    private void SetHover(bool hovering)
    {
        ScaleWrapper.Scale = hovering ? new Vector3(1.05f, 1.05f, 1) : Vector3.One;
        if (!IsDownloading)
        {
            return;
        }
        HoverLayer.Opacity = hovering ? 1 : 0;
        var visibility = hovering ? Visibility.Collapsed : Visibility.Visible;
        CoverInfo.Visibility = visibility;
        BadgeRow.Visibility = visibility;
    }

    private void OnCoverPointerEntered(object sender, PointerRoutedEventArgs e) => SetHover(true);

    private void OnCoverPointerExited(object sender, PointerRoutedEventArgs e) => SetHover(false);

    private void OnTitlePointerEntered(object sender, PointerRoutedEventArgs e)
        => TitleText.Foreground = ThemeBrushes.Get(this, "BrandPinkBrush");

    private void OnTitlePointerExited(object sender, PointerRoutedEventArgs e)
        => TitleText.Foreground = ThemeBrushes.Get(this, "Text1Brush");

    private void OnMorePointerEntered(object sender, PointerRoutedEventArgs e)
        => MoreButton.Background = ThemeBrushes.Get(this, "GraphBgThickBrush");

    private void OnMorePointerExited(object sender, PointerRoutedEventArgs e)
        => MoreButton.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);

    private void OnUpPointerEntered(object sender, PointerRoutedEventArgs e) => SetUpBrush("BrandPinkBrush");

    private void OnUpPointerExited(object sender, PointerRoutedEventArgs e) => SetUpBrush("Text3Brush");

    private void SetUpBrush(string key)
    {
        var brush = ThemeBrushes.Get(this, key);
        UpIcon.Foreground = brush;
        UpText.Foreground = brush;
    }

    private void OnToDetailPointerEntered(object sender, PointerRoutedEventArgs e) => SetToDetailBrush("BrandPinkBrush");

    private void OnToDetailPointerExited(object sender, PointerRoutedEventArgs e) => SetToDetailBrush("TextWhiteBrush");

    private void SetToDetailBrush(string key)
    {
        var brush = ThemeBrushes.Get(this, key);
        ToDetailText.Foreground = brush;
        ToDetailChevron.Stroke = brush;
    }

    private void OnControlPointerEntered(object sender, PointerRoutedEventArgs e)
        => ControlButton.Background = ThemeBrushes.Get(this, "BrandPinkBrush");

    private void OnControlPointerExited(object sender, PointerRoutedEventArgs e)
        => ControlButton.Background = ThemeBrushes.Get(this, "ControlButtonBrush");

    #endregion

    #region Actions

    private void OnCoverTapped(object sender, TappedRoutedEventArgs e) => Open();

    private void OnTitleTapped(object sender, TappedRoutedEventArgs e) => Open();

    private void Open()
    {
        if (IsDownloading || Entry is not { } entry)
        {
            return;
        }
        if (Group is { IsCollection: true } group)
        {
            App.MainWindow?.Navigate(AppRoutes.MineDownloadCollection, new NavigationArgs(group.GroupId));
            return;
        }
        if (StateTask is { Status: DownloadStatus.Damaged })
        {
            BiliToast.Show(this, "文件损坏，请重新下载");
            return;
        }
        DownloadActions.Play(entry);
    }

    private void OnUpTapped(object sender, TappedRoutedEventArgs e)
    {
        if (Entry is { } entry)
        {
            DownloadActions.OpenUpSpace(entry);
        }
    }

    private void OnToDetailTapped(object sender, TappedRoutedEventArgs e)
    {
        if (Entry is { } entry)
        {
            DownloadActions.OpenOnlineDetail(entry);
        }
        e.Handled = true;
    }

    private void OnControlTapped(object sender, TappedRoutedEventArgs e)
    {
        e.Handled = true;
        if (Entry is not DownloadTask task || DateTime.UtcNow - _lastControl < ControlDebounce)
        {
            return;
        }
        _lastControl = DateTime.UtcNow;
        var store = DownloadStores.Current;
        if (task.Status is DownloadStatus.Connecting or DownloadStatus.Downloading or DownloadStatus.Pending)
        {
            store.Pause(task);
        }
        else
        {
            store.Start(task);
        }
    }

    private IReadOnlyList<BiliMenuItem> BuildMenu()
    {
        var entry = Entry;
        var items = new List<BiliMenuItem>();
        if (entry is null)
        {
            return items;
        }
        if (!IsDownloading)
        {
            if (Group is { IsCollection: true })
            {
                items.Add(new BiliMenuItem("播放全部", () => DownloadActions.Play(entry)));
            }
            else
            {
                items.Add(new BiliMenuItem("播放", Open));
            }
            if (CompletedFile() is { } path)
            {
                items.Add(new BiliMenuItem("打开文件位置", () => RevealFile(path)));
            }
        }
        items.Add(new BiliMenuItem("在线详情页", () => DownloadActions.OpenOnlineDetail(entry)));
        items.Add(new BiliMenuItem("删除", ConfirmDelete));
        return items;
    }

    /// <summary>Exported file of a completed entry; a collection uses its first completed item.</summary>
    private string? CompletedFile()
    {
        var task = Entry as DownloadTask ?? Group?.Items.FirstOrDefault(i => i.Status == DownloadStatus.Completed);
        return task is { Status: DownloadStatus.Completed, FilePath: { Length: > 0 } path } ? path : null;
    }

    private void RevealFile(string path)
    {
        if (!File.Exists(path))
        {
            BiliToast.Show(this, "文件损坏，请重新下载");
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false });
        }
        catch (Win32Exception ex)
        {
            AppLog.Write("download", $"reveal failed: {ex.Message}");
        }
    }

    private async void ConfirmDelete()
    {
        var entry = Entry;
        if (entry is null || !await BiliDialog.ConfirmAsync(this, "确认删除该缓存项吗？", "删除"))
        {
            return;
        }
        var store = DownloadStores.Current;
        switch (entry)
        {
            case DownloadTask task when IsDownloading:
                store.DeleteTask(task);
                break;
            case DownloadTask task when OwnerGroup is { } owner:
                store.DeleteGroupItem(owner, task);
                break;
            case DownloadGroup group:
                store.DeleteGroup(group);
                break;
        }
    }

    #endregion
}
