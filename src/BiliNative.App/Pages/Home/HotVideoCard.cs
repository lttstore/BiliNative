using BiliNative.App.Controls;
using BiliNative.App.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace BiliNative.App.Pages.Home;

/// <summary>Style of the note capsule under a 热门 video card.</summary>
internal enum HotNoteStyle
{
    /// <summary>每周必看 recommend reason: 12px text3 on graph_bg_regular.</summary>
    Reason,

    /// <summary>入站必刷 achievement: orange text on a light orange fill.</summary>
    Achievement,
}

/// <summary>
/// A video of a 热门 list: its ranking position (0 for none) and curator note (null for none, empty for a blank
/// capsule row).
/// </summary>
internal sealed record HotVideoItem(VideoCardItem Video, int Rank = 0, string? Note = null, HotNoteStyle NoteStyle = HotNoteStyle.Reason);

/// <summary>
/// <see cref="VideoCard"/> of the 热门 lists, optionally with a ranking badge at the top left and a note capsule
/// (23 high, 4 below the card, radius 4) that opens the video like the card.
/// </summary>
internal sealed partial class HotVideoCard : UserControl
{
    private const double NoteHeight = 23;
    private const double NoteMarginTop = 4;

    private readonly VideoCard _card = new() { MenuItems = static _ => [] };
    private readonly RankBadge _rank = new()
    {
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
        Visibility = Visibility.Collapsed,
    };

    private readonly TextBlock _noteText = new()
    {
        FontSize = 12,
        LineHeight = 15,
        LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
        MaxLines = 1,
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private readonly Border _note;
    private HotVideoItem? _item;

    public HotVideoCard()
    {
        _note = HandCursor.Apply(new Border
        {
            Height = NoteHeight,
            Margin = new Thickness(0, NoteMarginTop, 0, 0),
            Padding = new Thickness(8, 4, 8, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            CornerRadius = new CornerRadius(4),
            Child = _noteText,
            Visibility = Visibility.Collapsed,
        });
        _note.Tapped += OnNoteTapped;
        Grid.SetRow(_note, 1);

        var root = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto },
            },
            Children = { _card, _rank, _note },
        };
        Content = root;
        _card.Invoked += _ => Invoke();
        ThemeBrushes.Track(this, () => ApplyNoteStyle());
    }

    /// <summary>Raised when the card or its note is clicked.</summary>
    public event Action<VideoCardItem>? Invoked;

    public void Bind(HotVideoItem item)
    {
        _item = item;
        _card.Bind(item.Video);
        _rank.Visibility = item.Rank > 0 ? Visibility.Visible : Visibility.Collapsed;
        _rank.Rank = item.Rank;
        // An empty note keeps its row so every card of a noted list has the same height.
        _note.Visibility = item.Note is null ? Visibility.Collapsed : Visibility.Visible;
        _note.Opacity = string.IsNullOrEmpty(item.Note) ? 0 : 1;
        _note.IsHitTestVisible = !string.IsNullOrEmpty(item.Note);
        _noteText.Text = item.Note ?? string.Empty;
        ToolTipService.SetToolTip(_note, string.IsNullOrEmpty(item.Note) ? null : item.Note);
        ApplyNoteStyle();
    }

    public void Unbind()
    {
        _item = null;
        _card.Unbind();
    }

    private void ApplyNoteStyle()
    {
        var achievement = _item?.NoteStyle == HotNoteStyle.Achievement;
        _note.Background = ThemeBrushes.Get(this, achievement ? "Or1Brush" : "GraphBgRegularBrush");
        _noteText.Foreground = ThemeBrushes.Get(this, achievement ? "Or5Brush" : "Text3Brush");
    }

    private void OnNoteTapped(object sender, TappedRoutedEventArgs e)
    {
        e.Handled = true;
        Invoke();
    }

    private void Invoke()
    {
        if (_item is { } item)
        {
            Invoked?.Invoke(item.Video);
        }
    }
}
