using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace BiliNative.App.Controls;

public enum MenuTrigger
{
    Click,
    Hover,
}

/// <summary>
/// `drop-down-list` (40px rows, 27px left inset), `dropdown_select--content` (8x16 padded rows), or a compact panel
/// for one or two actions whose rows are inset with rounded corners.
/// </summary>
public enum MenuStyle
{
    ActionList,
    Select,
    Compact,
}

/// <param name="Suffix">Pink text appended to the label, e.g. （大会员专享）.</param>
/// <param name="IconGlyph">Optional leading icon key (tinted like the label).</param>
/// <param name="IsSelected">The current value of a select menu; shown with the hover fill.</param>
public sealed record BiliMenuItem(
    string Text,
    Action Invoke,
    bool IsDanger = false,
    bool IsEnabled = true,
    string? Suffix = null,
    string? IconGlyph = null,
    bool IsSelected = false);

/// <summary>
/// Popup menu bound to an anchor element, opened by click or hover and aligned to the anchor's bottom-end corner
/// (top-end corner when the window has no room below).
/// Items are requested each time the menu opens so enabled states stay current.
/// </summary>
public sealed class BiliMenu
{
    private static readonly TimeSpan HoverCloseDelay = TimeSpan.FromMilliseconds(160);
    private static readonly TimeSpan ReopenGuard = TimeSpan.FromMilliseconds(250);

    private readonly FrameworkElement _anchor;
    private readonly MenuTrigger _trigger;
    private readonly Func<IReadOnlyList<BiliMenuItem>> _items;
    private readonly double _width;
    private readonly MenuStyle _style;
    private readonly double _maxHeight;
    private readonly DispatcherQueueTimer _closeTimer;
    private Popup? _popup;
    private DateTime _closedAt = DateTime.MinValue;

    /// <param name="maxHeight">Height above which the rows scroll inside the panel.</param>
    public BiliMenu(
        FrameworkElement anchor,
        MenuTrigger trigger,
        Func<IReadOnlyList<BiliMenuItem>> items,
        double width,
        MenuStyle style = MenuStyle.ActionList,
        double maxHeight = double.PositiveInfinity)
        : this(anchor, trigger, items, width, style, maxHeight, attached: true)
    {
    }

    /// <param name="attached">Opens on the anchor's click or hover; otherwise only through <see cref="ShowAt"/>.</param>
    private BiliMenu(
        FrameworkElement anchor,
        MenuTrigger trigger,
        Func<IReadOnlyList<BiliMenuItem>> items,
        double width,
        MenuStyle style,
        double maxHeight,
        bool attached)
    {
        _anchor = anchor;
        _trigger = trigger;
        _items = items;
        _width = width;
        _style = style;
        _maxHeight = maxHeight;
        _closeTimer = anchor.DispatcherQueue.CreateTimer();
        _closeTimer.Interval = HoverCloseDelay;
        _closeTimer.IsRepeating = false;
        _closeTimer.Tick += (_, _) => Close();

        if (!attached)
        {
            return;
        }
        if (trigger == MenuTrigger.Hover)
        {
            anchor.PointerEntered += (_, _) => { _closeTimer.Stop(); Open(); };
            anchor.PointerExited += (_, _) => _closeTimer.Start();
        }
        else if (anchor is ButtonBase button)
        {
            button.Click += (_, _) => Toggle();
        }
        else
        {
            anchor.Tapped += (_, _) => Toggle();
        }
        anchor.Unloaded += (_, _) => Close();
    }

    public event Action<bool>? OpenChanged;

    public bool IsOpen => _popup?.IsOpen == true;

    private void Toggle()
    {
        if (IsOpen)
        {
            Close();
        }
        else if (DateTime.UtcNow - _closedAt > ReopenGuard)
        {
            Open();
        }
    }

    public void Open()
    {
        if (IsOpen || _anchor.XamlRoot is null || !_anchor.IsLoaded)
        {
            return;
        }
        if (_anchor is Control { IsEnabled: false })
        {
            return;
        }

        var origin = _anchor.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0));
        Show(origin.X + _anchor.ActualWidth - _width, origin.Y + _anchor.ActualHeight, origin.Y);
    }

    /// <summary>
    /// Opens a click menu at a point of <paramref name="owner"/>, such as where it was right-clicked: below and to the
    /// right of the point, moved left or above it where the window has no room.
    /// </summary>
    /// <param name="closed">Called once the menu has closed.</param>
    public static void ShowAt(
        FrameworkElement owner,
        Windows.Foundation.Point point,
        IReadOnlyList<BiliMenuItem> items,
        double width,
        MenuStyle style = MenuStyle.Select,
        Action? closed = null)
    {
        if (owner.XamlRoot is null || !owner.IsLoaded || items.Count == 0)
        {
            return;
        }
        var menu = new BiliMenu(owner, MenuTrigger.Click, () => items, width, style, double.PositiveInfinity, attached: false);
        RoutedEventHandler unloaded = (_, _) => menu.Close();
        owner.Unloaded += unloaded;
        menu.OpenChanged += open =>
        {
            if (!open)
            {
                owner.Unloaded -= unloaded;
                closed?.Invoke();
            }
        };
        var origin = owner.TransformToVisual(null).TransformPoint(point);
        menu.Show(origin.X, origin.Y, origin.Y);
    }

    /// <summary>Opens the popup with its left edge at <paramref name="left"/>, kept inside the window.</summary>
    /// <param name="bottom">Where the menu opens downwards from.</param>
    /// <param name="top">Where the menu opens upwards from when there is no room below.</param>
    private void Show(double left, double bottom, double top)
    {
        var items = _items();
        if (items.Count == 0)
        {
            return;
        }
        var content = BuildContent(items);
        var rootWidth = _anchor.XamlRoot.Size.Width;
        var x = Math.Clamp(left, 4, Math.Max(4, rootWidth - _width - 4));

        // Opens below the anchor; when the window has no room left below, it opens above instead.
        var rootHeight = _anchor.XamlRoot.Size.Height;
        content.Measure(new Windows.Foundation.Size(_width, double.PositiveInfinity));
        var height = content.DesiredSize.Height;
        var below = bottom + 2;
        var above = top - 2 - height;
        var y = below + height <= rootHeight - 4 || above < 4 ? below : above;

        _popup = new Popup
        {
            XamlRoot = _anchor.XamlRoot,
            Child = content,
            IsLightDismissEnabled = _trigger == MenuTrigger.Click,
            HorizontalOffset = x,
            VerticalOffset = y,
        };
        _popup.Closed += OnPopupClosed;
        _popup.IsOpen = true;
        OpenChanged?.Invoke(true);
    }

    public void Close()
    {
        _closeTimer.Stop();
        if (_popup is { IsOpen: true } popup)
        {
            popup.IsOpen = false;
        }
    }

    private void OnPopupClosed(object? sender, object e)
    {
        if (sender is Popup popup)
        {
            popup.Closed -= OnPopupClosed;
        }
        _popup = null;
        _closedAt = DateTime.UtcNow;
        OpenChanged?.Invoke(false);
    }

    private FrameworkElement BuildContent(IReadOnlyList<BiliMenuItem> items)
    {
        var stack = new StackPanel();
        foreach (var item in items)
        {
            stack.Children.Add(BuildRow(item));
        }

        var panel = new Border
        {
            Width = _width,
            Padding = _style switch
            {
                MenuStyle.ActionList => new Thickness(0, 12, 0, 12),
                MenuStyle.Compact => new Thickness(6),
                _ => new Thickness(0, 8, 0, 8),
            },
            Background = ThemeBrushes.Get(_anchor, "Bg1FloatBrush"),
            BorderBrush = ThemeBrushes.Get(_anchor, "LineRegularBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            RequestedTheme = _anchor.ActualTheme,
            Child = double.IsFinite(_maxHeight)
                ? new ScrollViewer { Content = stack, MaxHeight = _maxHeight, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }
                : stack,
        };
        if (_trigger == MenuTrigger.Hover)
        {
            panel.PointerEntered += (_, _) => _closeTimer.Stop();
            panel.PointerExited += (_, _) => _closeTimer.Start();
        }
        return panel;
    }

    private FrameworkElement BuildRow(BiliMenuItem item)
    {
        var labelBrush = item.IsDanger ? ThemeBrushes.Get(_anchor, "StressRedBrush")
            : item.IsEnabled ? ThemeBrushes.Get(_anchor, "Text2Brush")
            : ThemeBrushes.Get(_anchor, "Text3Brush");

        var content = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (item.IconGlyph is not null)
        {
            content.Children.Add(new BiliIcon
            {
                Glyph = item.IconGlyph,
                Width = 16,
                Height = 16,
                Margin = new Thickness(0, 0, 4, 0),
                Foreground = labelBrush,
            });
        }
        content.Children.Add(new TextBlock { Text = item.Text, FontSize = 14, Foreground = labelBrush });
        if (item.Suffix is not null)
        {
            content.Children.Add(new TextBlock
            {
                Text = item.Suffix,
                FontSize = 14,
                Foreground = ThemeBrushes.Get(_anchor, "BrandPinkBrush"),
            });
        }

        // dropdown_select--content: hover and the selected option share the graph_bg_thick fill.
        var hover = ThemeBrushes.Get(_anchor, "GraphBgThickBrush");
        Brush rest = item.IsSelected ? hover : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var row = new Grid
        {
            Height = _style == MenuStyle.ActionList ? 40 : 36,
            Padding = new Thickness(_style switch { MenuStyle.ActionList => 27, MenuStyle.Compact => 12, _ => 16 }, 0, _style == MenuStyle.Compact ? 12 : 16, 0),
            CornerRadius = new CornerRadius(_style == MenuStyle.Compact ? 4 : 0),
            Background = rest,
            Opacity = item.IsEnabled ? 1 : 0.4,
            Children = { content },
        };
        if (item.IsEnabled)
        {
            HandCursor.Apply(row);
            row.PointerEntered += (_, _) => row.Background = hover;
            row.PointerExited += (_, _) => row.Background = rest;
            row.Tapped += (_, _) =>
            {
                Close();
                item.Invoke();
            };
        }
        return row;
    }
}
