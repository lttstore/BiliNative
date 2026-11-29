using System.Numerics;
using BiliNative.App.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;

namespace BiliNative.App.Pages.Mine;

/// <summary>
/// `.mine-nav` tabs: 16px/500 labels, 32 apart with no left padding on the first item, 45 high,
/// 18x3 pink slider under the selected label (moves in .35s).
/// </summary>
public sealed partial class MineNavTabs : Grid
{
    private const double SliderWidth = 18;
    private const double Gutter = 32;

    private readonly StackPanel _items = new() { Orientation = Orientation.Horizontal };
    private readonly Rectangle _slider = new()
    {
        Width = SliderWidth,
        Height = 3,
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Bottom,
        Opacity = 0,
    };

    private readonly List<Button> _buttons = [];
    private int _selectedIndex = -1;
    private int _hoverIndex = -1;

    public MineNavTabs()
    {
        Height = 45;
        Children.Add(_items);
        Children.Add(_slider);
        _slider.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(350) };
        ThemeBrushes.Track(this, () => Refresh());
        Loaded += (_, _) => Refresh();
    }

    public event EventHandler<int>? SelectionChanged;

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
                Padding = new Thickness(index == 0 ? 0 : Gutter / 2, 10, Gutter / 2, 15),
                VerticalContentAlignment = VerticalAlignment.Top,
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
        var selected = _buttons[_selectedIndex];
        var textWidth = ((TextBlock)selected.Content).ActualWidth;
        x += selected.Padding.Left + (textWidth - SliderWidth) / 2;
        if (_slider.Opacity == 0)
        {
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
