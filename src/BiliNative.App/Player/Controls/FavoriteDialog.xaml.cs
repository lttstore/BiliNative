using BiliNative.App.Controls;
using BiliNative.App.Services;
using BiliNative.Network;
using BiliNative.Network.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace BiliNative.App.Player.Controls;

/// <summary>The folders to add and remove the video from, and whether it stays favorited afterwards.</summary>
public sealed record FavoriteChange(long Aid, IReadOnlyList<long> Add, IReadOnlyList<long> Remove, bool FavoritedAfter);

/// <summary>
/// 选择收藏夹 dialog: the account's folders with the video's current folders checked; a video not yet favorited
/// starts with the default folder checked. 确定 applies the difference.
/// </summary>
public sealed partial class FavoriteDialog : UserControl
{
    /// <summary>Folder capacity: the default folder holds 50000 items, the others 1000.</summary>
    private const int DefaultFolderCapacity = 50000;
    private const int FolderCapacity = 1000;

    private readonly List<(FavoriteFolderState Folder, Border Item, CheckBox Check)> _rows = [];
    private readonly HashSet<long> _checked = [];
    private Func<CancellationToken, Task<IReadOnlyList<FavoriteFolderState>>>? _loader;
    private CancellationTokenSource? _loadCts;
    private long _aid;
    private bool _busy;

    public FavoriteDialog()
    {
        InitializeComponent();
        ThemeBrushes.Track(this, () => Refresh());
    }

    public event EventHandler<FavoriteChange>? SaveRequested;

    public event EventHandler? CloseRequested;

    /// <summary>Loads the folders of the video <paramref name="aid"/> through <paramref name="loader"/>.</summary>
    internal void Show(long aid, Func<CancellationToken, Task<IReadOnlyList<FavoriteFolderState>>> loader)
    {
        _aid = aid;
        _loader = loader;
        _busy = false;
        _ = LoadAsync();
    }

    /// <summary>Stops a running load; called when the dialog closes.</summary>
    public void Cancel() => _loadCts?.Cancel();

    /// <summary>Disables 确定 while the request runs.</summary>
    public void SetBusy(bool busy)
    {
        _busy = busy;
        Refresh();
    }

    private async Task LoadAsync()
    {
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        _rows.Clear();
        _checked.Clear();
        FolderList.Children.Clear();
        FolderScroller.Visibility = Visibility.Collapsed;
        ErrorPanel.Visibility = Visibility.Collapsed;
        LoadingRing.IsActive = true;
        Refresh();
        try
        {
            var folders = await _loader!(cts.Token);
            if (cts.IsCancellationRequested)
            {
                return;
            }
            LoadingRing.IsActive = false;
            if (folders.Count == 0)
            {
                ShowError("没有可用的收藏夹");
                return;
            }
            Build(folders);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is BiliApiException or HttpRequestException or TaskCanceledException)
        {
            if (!cts.IsCancellationRequested)
            {
                LoadingRing.IsActive = false;
                ShowError(await ApiErrors.FailureMessageAsync(ex, "加载收藏夹列表失败"));
            }
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorPanel.Visibility = Visibility.Visible;
        Refresh();
    }

    private void Build(IReadOnlyList<FavoriteFolderState> folders)
    {
        foreach (var folder in folders.Where(f => f.ContainsVideo))
        {
            _checked.Add(folder.Id);
        }
        if (_checked.Count == 0 && (folders.FirstOrDefault(f => f.IsDefault) ?? folders[0]) is { } fallback && !IsFull(fallback))
        {
            _checked.Add(fallback.Id);
        }

        // Folders already holding the video come first, as in the official client.
        foreach (var folder in folders.OrderByDescending(f => f.ContainsVideo))
        {
            var check = new CheckBox
            {
                Style = (Style)Resources["PlayerDialogCheckStyle"],
                IsHitTestVisible = false,
                Content = new TextBlock { Text = folder.Title, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 180 },
            };
            var info = new TextBlock
            {
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var grid = new Grid();
            grid.Children.Add(check);
            grid.Children.Add(info);
            var item = new Border
            {
                Height = 42,
                Padding = new Thickness(12, 0, 12, 0),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Child = grid,
            };
            item.Tapped += (_, _) =>
            {
                if (_busy || (!_checked.Contains(folder.Id) && IsFull(folder)))
                {
                    return;
                }
                if (!_checked.Remove(folder.Id))
                {
                    _checked.Add(folder.Id);
                }
                Refresh();
            };
            _rows.Add((folder, item, check));
            FolderList.Children.Add(item);
        }
        FolderScroller.Visibility = Visibility.Visible;
        Refresh();
    }

    private static bool IsFull(FavoriteFolderState folder)
        => !folder.ContainsVideo && folder.MediaCount >= (folder.IsDefault ? DefaultFolderCapacity : FolderCapacity);

    private bool HasChanges => _rows.Any(row => _checked.Contains(row.Folder.Id) != row.Folder.ContainsVideo);

    private bool CanSave => !_busy && _rows.Count > 0 && HasChanges;

    private void Refresh()
    {
        foreach (var (folder, item, check) in _rows)
        {
            var isChecked = _checked.Contains(folder.Id);
            var full = !isChecked && IsFull(folder);
            check.IsChecked = isChecked;
            item.Opacity = full ? 0.5 : 1;
            HandCursor.SetIsEnabled(item, !full);
            var count = folder.MediaCount + (isChecked ? 1 : 0) - (folder.ContainsVideo ? 1 : 0);
            var info = (TextBlock)((Grid)item.Child).Children[1];
            info.Text = $"{(folder.IsPrivate ? "私密" : "公开")}  {count}个内容";
            info.Foreground = ThemeBrushes.Get(this, "Text3Brush");
            if (isChecked)
            {
                var pink = ((SolidColorBrush)ThemeBrushes.Get(this, "BrandPinkBrush")).Color;
                item.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x1A, pink.R, pink.G, pink.B));
                item.BorderBrush = ThemeBrushes.Get(this, "BrandPinkBrush");
            }
            else
            {
                item.Background = ThemeBrushes.Get(this, "GraphBgThickBrush");
                item.BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            }
        }
        SaveButton.IsEnabled = CanSave;
        SaveButton.Background = ThemeBrushes.Get(this, CanSave ? "BrandPinkBrush" : "Text3Brush");
    }

    /// <summary>E inside the dialog saves, as in the official client.</summary>
    public void Save()
    {
        if (!CanSave)
        {
            return;
        }
        var add = _rows.Where(r => !r.Folder.ContainsVideo && _checked.Contains(r.Folder.Id)).Select(r => r.Folder.Id).ToList();
        var remove = _rows.Where(r => r.Folder.ContainsVideo && !_checked.Contains(r.Folder.Id)).Select(r => r.Folder.Id).ToList();
        SaveRequested?.Invoke(this, new FavoriteChange(_aid, add, remove, _checked.Count > 0));
    }

    private void OnSaveClick(object sender, RoutedEventArgs e) => Save();

    private void OnRetryClick(object sender, RoutedEventArgs e) => _ = LoadAsync();

    private void OnCloseClick(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);
}
