using BiliNative.App.Controls;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace BiliNative.App.Player.Controls;

/// <summary>
/// The entries of an <see cref="EpisodeList"/> as cards with their cover, title and position; the entry being
/// played is marked 播放中 and drawn in pink. Only the cards in view are created, so a long collection costs no more
/// than a short one.
/// </summary>
public sealed partial class EpisodeCardList : UserControl
{
    /// <summary>Height of a card and the space between two, as laid out by the template.</summary>
    private const double ItemPitch = 84 + 2;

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

    public EpisodeCardList()
    {
        InitializeComponent();
        ThemeBrushes.Track(this, RestyleAll);
    }

    /// <summary>Raised when a card is clicked.</summary>
    public event Action<EpisodeEntry>? EpisodeInvoked;

    /// <summary>Drawn for the dark translucent panel over the video rather than in the colours of the theme.</summary>
    public bool IsOverlay { get; set; }

    /// <summary>Shows the entries of <paramref name="list"/>, with the one at <paramref name="current"/> marked as being played.</summary>
    public void Show(EpisodeList? list, int current)
    {
        _current = current;
        if (!ReferenceEquals(_list, list))
        {
            _list = list;
            _hovered = null;
            Repeater.ItemsSource = list?.Entries;
            Scroller.ChangeView(null, 0, null, true);
        }
        RestyleAll();
    }

    /// <summary>Marks the entry at <paramref name="index"/> as the one being played.</summary>
    public void SetCurrent(int index)
    {
        if (index == _current)
        {
            return;
        }
        var previous = _current;
        _current = index;
        Restyle(previous);
        Restyle(index);
    }

    /// <summary>Scrolls the list so that the entry being played stands in its upper part.</summary>
    public void ScrollToCurrent()
    {
        if (_current < 0 || Visibility != Visibility.Visible)
        {
            return;
        }
        // A list just set or shown has no extent yet, and an offset beyond the extent would be cut back to it.
        Scroller.UpdateLayout();
        // Cards out of view do not exist yet, so the offset comes from the fixed pitch of the layout.
        var top = _current * ItemPitch - Math.Max(0, Scroller.ViewportHeight - ItemPitch) * 0.3;
        Scroller.ChangeView(null, Math.Max(0, top), null, true);
    }

    private void OnElementPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (args.Element is Grid card)
        {
            Paint(card, args.Index, hovered: false);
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
        var card = (Grid)sender;
        var previous = _hovered;
        _hovered = card;
        if (previous is not null && !ReferenceEquals(previous, card))
        {
            Paint(previous, Repeater.GetElementIndex(previous), hovered: false);
        }
        Paint(card, Repeater.GetElementIndex(card), hovered: true);
    }

    private void OnItemPointerExited(object sender, PointerRoutedEventArgs e)
    {
        var card = (Grid)sender;
        if (ReferenceEquals(_hovered, card))
        {
            _hovered = null;
        }
        Paint(card, Repeater.GetElementIndex(card), hovered: false);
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

    private void Restyle(int index)
    {
        if (index >= 0 && Repeater.TryGetElement(index) is Grid card)
        {
            Paint(card, index, ReferenceEquals(card, _hovered));
        }
    }

    private void Paint(Grid card, int index, bool hovered)
    {
        if (index < 0)
        {
            return;
        }
        var current = index == _current;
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
}
