using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace BiliNative.App.Controls;

public enum BiliTabBarStyle
{
    /// <summary>`vui_button--tab`: 32 high, 0 15 padding, radius 4, 14px text1; selected pink on brand_pink_thin.</summary>
    Button,

    /// <summary>`filter_buttons`: 32 high, 0 14 padding, 13px text2 without background; hover and selected pink.</summary>
    Filter,

    /// <summary>Live sub-area row: 13px text2 items with 5 0 padding, 25 apart; hover and selected pink.</summary>
    Link,
}

/// <summary>Single-selection row of tab buttons that wraps onto further rows.</summary>
public sealed partial class BiliTabBar : UserControl
{
    private readonly WrapPanel _panel = new();
    private readonly List<Button> _buttons = [];
    private BiliTabBarStyle _style;
    private int _selectedIndex = -1;
    private int _hoverIndex = -1;

    public BiliTabBar()
    {
        BarStyle = BiliTabBarStyle.Button;
        Content = _panel;
        ActualThemeChanged += (_, _) => Refresh();
    }

    public event EventHandler<int>? SelectionChanged;

    /// <summary>Look of the items; set it before <see cref="SetItems"/>.</summary>
    public BiliTabBarStyle BarStyle
    {
        get => _style;
        set
        {
            _style = value;
            (_panel.HorizontalSpacing, _panel.VerticalSpacing) = value switch
            {
                BiliTabBarStyle.Button => (10d, 10d),
                BiliTabBarStyle.Link => (25d, 5d),
                _ => (0d, 0d),
            };
        }
    }

    /// <summary>Panel holding the items; its <see cref="WrapPanel.ContentHeight"/> tells how many rows they need.</summary>
    public WrapPanel Panel => _panel;

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            _selectedIndex = value;
            Refresh();
        }
    }

    public void SetItems(IEnumerable<string> labels)
    {
        _panel.Children.Clear();
        _buttons.Clear();
        _hoverIndex = -1;
        foreach (var label in labels)
        {
            var index = _buttons.Count;
            var button = new Button
            {
                Style = (Style)Application.Current.Resources["BiliBareButtonStyle"],
                Height = _style == BiliTabBarStyle.Link ? double.NaN : 32,
                Padding = _style switch
                {
                    BiliTabBarStyle.Button => new Thickness(15, 0, 15, 0),
                    BiliTabBarStyle.Filter => new Thickness(14, 0, 14, 0),
                    _ => new Thickness(0, 5, 0, 5),
                },
                CornerRadius = new CornerRadius(_style == BiliTabBarStyle.Button ? 4 : 0),
                Content = new TextBlock
                {
                    Text = label,
                    FontSize = _style == BiliTabBarStyle.Button ? 14 : 13,
                    LineHeight = 18,
                    LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            HandCursor.Apply(button);
            button.Click += (_, _) => Select(index);
            button.PointerEntered += (_, _) => { _hoverIndex = index; Refresh(); };
            button.PointerExited += (_, _) => { if (_hoverIndex == index) _hoverIndex = -1; Refresh(); };
            _buttons.Add(button);
            _panel.Children.Add(button);
        }
        Refresh();
    }

    private void Select(int index)
    {
        if (index == _selectedIndex)
        {
            return;
        }
        _selectedIndex = index;
        Refresh();
        SelectionChanged?.Invoke(this, index);
    }

    private void Refresh()
    {
        var pink = ThemeBrushes.Get(this, "BrandPinkBrush");
        var text = ThemeBrushes.Get(this, _style == BiliTabBarStyle.Button ? "Text1Brush" : "Text2Brush");
        var selectedBackground = ThemeBrushes.Get(this, "BrandPinkThinBrush");
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        for (var i = 0; i < _buttons.Count; i++)
        {
            var selected = i == _selectedIndex;
            ((TextBlock)_buttons[i].Content).Foreground = selected || i == _hoverIndex ? pink : text;
            _buttons[i].Background = selected && _style == BiliTabBarStyle.Button ? selectedBackground : clear;
        }
    }
}
