using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace BiliNative.App.Controls;

/// <summary>
/// Pink header tabs (vui_tabs, active-pink): items 16px/500 with 10x15 padding, 18x3 slider under the selected item.
/// </summary>
public sealed partial class HeaderTabStrip : Grid
{
    private const double SliderWidth = 18;
    private readonly StackPanel _items = new() { Orientation = Orientation.Horizontal };
    private readonly Rectangle _slider = new()
    {
        Width = SliderWidth,
        Height = 3,
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(0, 41, 0, 0),
        Opacity = 0,
    };

    private readonly List<Button> _buttons = [];
    private int _selectedIndex = -1;
    private int _hoverIndex = -1;

    public HeaderTabStrip()
    {
        Height = 44;
        Children.Add(_items);
        Children.Add(_slider);
        _slider.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(350) };
        ThemeBrushes.Track(this, () => Refresh());
        Loaded += (_, _) => Refresh();
    }

    public event EventHandler<int>? SelectionChanged;

    /// <summary>Element whose bounds should be excluded from the window drag region.</summary>
    public FrameworkElement HitTestArea => _items;

    public int SelectedIndex
    {
        get => _selectedIndex;
        set => Select(value, raise: false);
    }

    public void SetItems(IEnumerable<string> labels)
    {
        _items.Children.Clear();
        _buttons.Clear();
        foreach (var label in labels)
        {
            var index = _buttons.Count;
            var button = new Button
            {
                Style = (Style)Application.Current.Resources["BiliBareButtonStyle"],
                Padding = new Thickness(15, 10, 15, 10),
                Content = new TextBlock
                {
                    Text = label,
                    FontSize = 16,
                    FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                    LineHeight = 20,
                    LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                },
            };
            button.Click += (_, _) => Select(index, raise: true);
            button.PointerEntered += (_, _) => { _hoverIndex = index; Refresh(); };
            button.PointerExited += (_, _) => { if (_hoverIndex == index) _hoverIndex = -1; Refresh(); };
            button.SizeChanged += (_, _) => MoveSlider();
            _buttons.Add(button);
            _items.Children.Add(button);
        }
        Refresh();
    }

    private void Select(int index, bool raise)
    {
        if (index == _selectedIndex)
        {
            return;
        }
        _selectedIndex = index;
        Refresh();
        if (raise)
        {
            SelectionChanged?.Invoke(this, index);
        }
    }

    private void Refresh()
    {
        var pink = ThemeBrushes.Get(this, "BrandPinkBrush");
        var text = ThemeBrushes.Get(this, "Text1Brush");
        _slider.Fill = pink;
        for (var i = 0; i < _buttons.Count; i++)
        {
            ((TextBlock)_buttons[i].Content).Foreground = i == _selectedIndex || i == _hoverIndex ? pink : text;
        }
        MoveSlider();
    }

    private void MoveSlider()
    {
        if (_selectedIndex < 0 || _selectedIndex >= _buttons.Count || _buttons[_selectedIndex].ActualWidth == 0)
        {
            _slider.Opacity = 0;
            return;
        }
        double x = 0;
        for (var i = 0; i < _selectedIndex; i++)
        {
            x += _buttons[i].ActualWidth;
        }
        x += (_buttons[_selectedIndex].ActualWidth - SliderWidth) / 2;
        if (_slider.Opacity == 0)
        {
            // First placement jumps without animating from the origin.
            var transition = _slider.TranslationTransition;
            _slider.TranslationTransition = null;
            _slider.Translation = new Vector3((float)x, 0, 0);
            _slider.TranslationTransition = transition;
            _slider.Opacity = 1;
        }
        else
        {
            _slider.Translation = new Vector3((float)x, 0, 0);
        }
    }
}
