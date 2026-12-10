using BiliNative.App.Controls;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Path = Microsoft.UI.Xaml.Shapes.Path;
using Windows.UI;

namespace BiliNative.App.Player.Controls;

/// <summary>
/// The entries of an <see cref="EpisodeList"/>, one under another: as cards with their cover, title and position, or
/// as compact numbered rows. The entry being played is drawn in pink. Only the entries in view are created, so a long
/// collection costs no more than a short one.
/// </summary>
public sealed partial class EpisodeCardList : UserControl
{
    /// <summary>Space between two entries, as laid out by the <see cref="StackLayout"/>.</summary>
    private const double Spacing = 2;

    private const double CardHeight = 84;
    private const double RowHeight = 66;

    private static readonly Brush Transparent = new SolidColorBrush(Colors.Transparent);

    // Over the video the list sits on a dark translucent panel whatever the theme.
    private static readonly Brush OverlayHover = new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));
    private static readonly Brush OverlayCurrent = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0x66, 0x99));
    private static readonly Brush OverlayTitle = new SolidColorBrush(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF));
    private static readonly Brush OverlayLabel = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));
    private static readonly Brush OverlayPink = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0x66, 0x99));

    private EpisodeList? _list;
    private int _current = -1;
    private Grid? _hovered;
    private bool _compact;
    private bool _folded;
    private bool _reversed;

    public EpisodeCardList()
    {
        InitializeComponent();
        ThemeBrushes.Track(this, RestyleAll);
    }

    /// <summary>Raised when an entry is clicked.</summary>
    public event Action<EpisodeEntry>? EpisodeInvoked;

    /// <summary>Drawn for the dark translucent panel over the video rather than in the colours of the theme.</summary>
    public bool IsOverlay { get; set; }

    /// <summary>
    /// Compact numbered rows with a small cover, for a list boxed on a tinted ground, rather than cards; the entry being
    /// played shows the playing bars in place of its number.
    /// </summary>
    public bool IsCompact
    {
        get => _compact;
        set
        {
            _compact = value;
            _hovered = null;
            Repeater.ItemTemplate = (DataTemplate)Resources[value ? "RowTemplate" : "CardTemplate"];
        }
    }

    /// <summary>Folded down to the entry being played alone; the list no longer scrolls by hand.</summary>
    public bool IsFolded
    {
        get => _folded;
        set
        {
            _folded = value;
            Scroller.Height = value ? EntryHeight : double.NaN;
            Scroller.VerticalScrollMode = value ? ScrollMode.Disabled : ScrollMode.Enabled;
            Scroller.VerticalScrollBarVisibility = value ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto;
            ScrollToCurrent();
        }
    }

    private double EntryHeight => _compact ? RowHeight : CardHeight;

    /// <summary>
    /// Shows the entries of <paramref name="list"/>, last to first when <paramref name="reversed"/>, with the entry at
    /// <paramref name="current"/> (its index in the list) marked as being played.
    /// </summary>
    public void Show(EpisodeList? list, int current, bool reversed = false)
    {
        _current = current;
        if (!ReferenceEquals(_list, list) || reversed != _reversed)
        {
            _list = list;
            _reversed = reversed;
            _hovered = null;
            Repeater.ItemsSource = list is null ? null : reversed ? list.Entries.Reverse().ToArray() : list.Entries;
            Scroller.ChangeView(null, 0, null, true);
        }
        RestyleAll();
    }

    /// <summary>Marks the entry at <paramref name="index"/> (its index in the list) as the one being played.</summary>
    public void SetCurrent(int index)
    {
        if (index == _current)
        {
            return;
        }
        var previous = _current;
        _current = index;
        Restyle(PositionOf(previous));
        Restyle(PositionOf(index));
    }

    /// <summary>
    /// Scrolls the list so that the entry being played stands in its upper part, or alone in view when folded.
    /// </summary>
    public void ScrollToCurrent()
    {
        if (Visibility != Visibility.Visible || (_current < 0 && !_folded))
        {
            return;
        }
        // A list just set or shown has no extent yet, and an offset beyond the extent would be cut back to it.
        Scroller.UpdateLayout();
        // Entries out of view do not exist yet, so the offset comes from the fixed pitch of the layout.
        var pitch = EntryHeight + Spacing;
        var position = Math.Max(0, PositionOf(_current));
        var top = _folded ? position * pitch : position * pitch - Math.Max(0, Scroller.ViewportHeight - pitch) * 0.3;
        Scroller.ChangeView(null, Math.Max(0, top), null, true);
    }

    /// <summary>Scrolls the list back to its first entry, the last of the list when reversed.</summary>
    public void ScrollToStart() => Scroller.ChangeView(null, 0, null, true);

    /// <summary>Where the entry at <paramref name="index"/> of the list stands in view; -1 for none.</summary>
    private int PositionOf(int index) =>
        index < 0 || _list is null ? -1 : _reversed ? _list.Entries.Count - 1 - index : index;

    private void OnElementPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (args.Element is Grid entry)
        {
            Paint(entry, args.Index, hovered: false);
        }
    }

    private void OnElementClearing(ItemsRepeater sender, ItemsRepeaterElementClearingEventArgs args)
    {
        if (ReferenceEquals(args.Element, _hovered))
        {
            _hovered = null;
        }
    }

    private void OnItemPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        var entry = (Grid)sender;
        var previous = _hovered;
        _hovered = entry;
        if (previous is not null && !ReferenceEquals(previous, entry))
        {
            Paint(previous, Repeater.GetElementIndex(previous), hovered: false);
        }
        Paint(entry, Repeater.GetElementIndex(entry), hovered: true);
    }

    private void OnItemPointerExited(object sender, PointerRoutedEventArgs e)
    {
        var entry = (Grid)sender;
        if (ReferenceEquals(_hovered, entry))
        {
            _hovered = null;
        }
        Paint(entry, Repeater.GetElementIndex(entry), hovered: false);
    }

    private void OnItemTapped(object sender, TappedRoutedEventArgs e)
    {
        // Over the video a tap must not reach the picture, where it would pause.
        e.Handled = true;
        if (((FrameworkElement)sender).Tag is EpisodeEntry entry)
        {
            EpisodeInvoked?.Invoke(entry);
        }
    }

    private void RestyleAll()
    {
        if (_list is null)
        {
            return;
        }
        for (var i = 0; i < _list.Entries.Count; i++)
        {
            Restyle(i);
        }
    }

    private void Restyle(int position)
    {
        if (position >= 0 && Repeater.TryGetElement(position) is Grid entry)
        {
            Paint(entry, position, ReferenceEquals(entry, _hovered));
        }
    }

    /// <summary>Draws the element at <paramref name="position"/> in view.</summary>
    private void Paint(Grid entry, int position, bool hovered)
    {
        if (position < 0)
        {
            // Let go by the layout: drawn again in full when it comes back into use.
            entry.Background = Transparent;
            return;
        }
        if (_compact)
        {
            PaintRow(entry, position, hovered);
        }
        else
        {
            PaintCard(entry, position, hovered);
        }
    }

    private void PaintCard(Grid card, int position, bool hovered)
    {
        var current = position == PositionOf(_current);
        var cover = (Grid)card.Children[0];
        var text = (StackPanel)card.Children[1];
        var title = (TextBlock)text.Children[0];
        var label = (TextBlock)text.Children[1];
        cover.Children[2].Visibility = current ? Visibility.Visible : Visibility.Collapsed;
        if (IsOverlay)
        {
            card.Background = current ? OverlayCurrent : hovered ? OverlayHover : Transparent;
            title.Foreground = current ? OverlayPink : OverlayTitle;
            label.Foreground = current ? OverlayPink : OverlayLabel;
        }
        else
        {
            card.Background = current ? ThemeBrushes.Get(this, "BrandPinkThinBrush")
                : hovered ? ThemeBrushes.Get(this, "GraphBgRegularBrush")
                : Transparent;
            title.Foreground = ThemeBrushes.Get(this, current ? "BrandPinkBrush" : "Text1Brush");
            label.Foreground = ThemeBrushes.Get(this, current ? "BrandPinkBrush" : "Text3Brush");
        }
    }

    private void PaintRow(Grid row, int position, bool hovered)
    {
        var current = position == PositionOf(_current);
        var marker = (Grid)row.Children[0];
        var number = (TextBlock)marker.Children[0];
        var bars = (Path)marker.Children[1];
        var title = (TextBlock)row.Children[2];
        number.Visibility = current ? Visibility.Collapsed : Visibility.Visible;
        bars.Visibility = current ? Visibility.Visible : Visibility.Collapsed;
        number.Foreground = ThemeBrushes.Get(this, "Text3Brush");
        bars.Stroke = ThemeBrushes.Get(this, "BrandPinkBrush");
        // The rows lie on the tinted ground of their box, where the hover lifts a row to the page ground.
        row.Background = current ? ThemeBrushes.Get(this, "BrandPinkThinBrush")
            : hovered ? ThemeBrushes.Get(this, "Bg1Brush")
            : Transparent;
        title.Foreground = ThemeBrushes.Get(this, current ? "BrandPinkBrush" : "Text1Brush");
    }
}
