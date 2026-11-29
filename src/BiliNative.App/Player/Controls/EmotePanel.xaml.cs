using BiliNative.App.Controls;
using BiliNative.App.Services;
using BiliNative.Network.Media;
using BiliNative.Network.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace BiliNative.App.Player.Controls;

/// <summary>
/// Emote picker of a comment box: the emotes of one package in a grid and a tab per package below it. Picture emotes
/// are chosen as their <c>[name]</c> token, text emoticons as they are.
/// </summary>
internal sealed partial class EmotePanel : UserControl
{
    private const double SmallCell = 40;
    private const double SmallImage = 28;
    private const double LargeCell = 80;
    private const double LargeImage = 62;
    private const double TextCellWidth = 160;
    private const double TextCellHeight = 32;
    private const double TabWidth = 36;
    private const double TabHeight = 32;
    private const double TabImage = 22;

    /// <summary>Emote pictures by URL and display size, shared by the panels of all comment boxes.</summary>
    private static readonly Dictionary<string, BitmapImage> s_images = [];

    private IReadOnlyList<EmotePackage>? _packages;
    private EmotePackage? _selected;
    private bool _loading;

    public EmotePanel()
    {
        InitializeComponent();
        ThemeBrushes.Track(this, () => MarkSelectedTab());
    }

    /// <summary>An emote was clicked; the argument is the text to put into the comment.</summary>
    public event Action<string>? EmoteChosen;

    /// <summary>Shows the packages of the current account; called whenever the panel opens.</summary>
    public void Load() => _ = LoadAsync();

    private async Task LoadAsync()
    {
        if (_loading)
        {
            return;
        }
        _loading = true;
        if (_packages is null)
        {
            ShowStatus("加载中…");
        }
        try
        {
            var packages = await EmoteCatalog.GetAsync();
            if (ReferenceEquals(packages, _packages))
            {
                return;
            }
            _packages = packages;
            BuildTabs(packages);
            if (packages.Count == 0)
            {
                Select(null);
                ShowStatus("暂无表情");
            }
            else
            {
                StatusButton.Visibility = Visibility.Collapsed;
                Select(packages[0]);
            }
        }
        catch (Exception ex) when (EmoteCatalog.IsRequestFailure(ex))
        {
            AppLog.Write("comment", $"emote packages failed: {ex.Message}");
            if (_packages is null)
            {
                ShowStatus("加载失败，点击重试");
            }
        }
        finally
        {
            _loading = false;
        }
    }

    private void ShowStatus(string text)
    {
        StatusText.Text = text;
        StatusButton.Visibility = Visibility.Visible;
    }

    private void BuildTabs(IReadOnlyList<EmotePackage> packages)
    {
        Tabs.Children.Clear();
        foreach (var package in packages)
        {
            var tab = new Button
            {
                Width = TabWidth,
                Height = TabHeight,
                Style = (Style)Resources["EmoteCellStyle"],
                Tag = package,
                Content = GetImage(package.IconUrl, TabImage) is { } icon
                    ? new Image { Width = TabImage, Height = TabImage, Source = icon }
                    : new TextBlock { Text = package.Name.Length > 0 ? package.Name[..1] : string.Empty },
            };
            BiliToolTip.SetText(tab, package.Name);
            tab.Click += (_, _) => Select(package);
            Tabs.Children.Add(tab);
        }
    }

    private void Select(EmotePackage? package)
    {
        _selected = package;
        var (width, height) = CellSize(package);
        EmoteRepeater.Layout = new UniformGridLayout { MinItemWidth = width, MinItemHeight = height };
        EmoteRepeater.ItemsSource = package?.Emotes;
        Scroller.ChangeView(null, 0, null, true);
        MarkSelectedTab();
    }

    private static (double Width, double Height) CellSize(EmotePackage? package) => package switch
    {
        { IsText: true } => (TextCellWidth, TextCellHeight),
        { IsLarge: true } => (LargeCell, LargeCell),
        _ => (SmallCell, SmallCell),
    };

    private void MarkSelectedTab()
    {
        foreach (var tab in Tabs.Children.OfType<Button>())
        {
            if (ReferenceEquals(tab.Tag, _selected))
            {
                tab.Background = ThemeBrushes.Get(this, "GraphBgThickBrush");
            }
            else
            {
                tab.ClearValue(BackgroundProperty);
            }
        }
    }

    private void OnEmotePrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (_selected is not { } package || args.Index >= package.Emotes.Count)
        {
            return;
        }
        var emote = package.Emotes[args.Index];
        var cell = (Button)args.Element;
        var (width, height) = CellSize(package);
        cell.Width = width;
        cell.Height = height;
        cell.Tag = emote.Text;
        if (package.IsText)
        {
            cell.Content = new TextBlock
            {
                Margin = new Thickness(6, 0, 6, 0),
                Text = emote.Text,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            BiliToolTip.SetText(cell, null);
        }
        else
        {
            var size = package.IsLarge ? LargeImage : SmallImage;
            cell.Content = new Image { Width = size, Height = size, Source = GetImage(emote.ImageUrl, size) };
            BiliToolTip.SetText(cell, emote.Text.Trim('[', ']'));
        }
    }

    /// <summary>The picture decoded for <paramref name="size"/> logical pixels; null without a usable URL.</summary>
    private static BitmapImage? GetImage(string url, double size)
    {
        if (string.IsNullOrEmpty(url))
        {
            return null;
        }
        var key = url + "|" + size;
        if (!s_images.TryGetValue(key, out var image))
        {
            // Twice the display size keeps the picture sharp on scaled displays.
            var pixels = (int)size * 2;
            if (!Uri.TryCreate(BiliImageUrl.Resize(url, pixels, pixels, BiliImageFormat.WebP, crop: false), UriKind.Absolute, out var uri))
            {
                return null;
            }
            image = new BitmapImage
            {
                DecodePixelType = DecodePixelType.Logical,
                DecodePixelWidth = (int)size,
                UriSource = uri,
            };
            s_images[key] = image;
        }
        return image;
    }

    private void OnEmoteClick(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is string text)
        {
            EmoteChosen?.Invoke(text);
        }
    }

    private void OnStatusClick(object sender, RoutedEventArgs e)
    {
        if (_packages is null)
        {
            Load();
        }
    }

    // The wheel moves the tab row sideways.
    private void OnTabsWheel(object sender, PointerRoutedEventArgs e)
    {
        var delta = e.GetCurrentPoint(TabScroller).Properties.MouseWheelDelta;
        TabScroller.ChangeView(TabScroller.HorizontalOffset - delta, null, null);
        e.Handled = true;
    }
}
