using System.Numerics;
using BiliNative.App.Services;
using BiliNative.Network.Models;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using VirtualKey = Windows.System.VirtualKey;

namespace BiliNative.App.Controls;

/// <summary>
/// Header search box (header_search) with its dropdown: search history and hot searches for an empty box, keyword
/// suggestions while typing (docs/ui-spec/02-main-window.md section 9.1).
/// </summary>
/// <remarks>
/// The box is "editing" while the input has focus; editing expands it and shows the dropdown. The dropdown rows are not
/// focusable, so clicking them keeps the focus in the input. Leaving the editing state hands the focus to
/// <see cref="FocusSink"/> so the next click focuses the input again.
/// </remarks>
public sealed partial class HeaderSearchBox : UserControl
{
    private const double NormalWidth = 300;
    private const double ActiveWidth = 430;
    private const int HotSearchCount = 10;
    private const int HistoryCollapsedRows = 2;
    private static readonly TimeSpan SuggestDelay = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan HotSearchLifetime = TimeSpan.FromMinutes(5);

    private static IReadOnlyList<HotSearchItem> s_hotSearches = [];
    private static DateTime s_hotSearchesLoadedAt = DateTime.MinValue;
    private static bool s_hotSearchesLoading;

    private readonly DispatcherQueueTimer _suggestTimer;
    private readonly List<Grid> _navRows = [];
    private readonly List<string> _navKeywords = [];
    private CancellationTokenSource? _suggestCts;
    private IReadOnlyList<SearchSuggestion> _suggestions = [];
    private string _suggestTerm = string.Empty;
    private int _selectedIndex = -1;
    private bool _historyExpanded;
    private bool _pointerOver;
    private bool _editing;
    private bool _keepExpanded;

    public HeaderSearchBox()
    {
        InitializeComponent();

        _suggestTimer = DispatcherQueue.CreateTimer();
        _suggestTimer.Interval = SuggestDelay;
        _suggestTimer.IsRepeating = false;
        _suggestTimer.Tick += (_, _) => _ = LoadSuggestionsAsync(Input.Text.Trim());

        // The input is shorter than the box; a press anywhere in the box focuses it. Pressing the input itself is
        // handled by the TextBox, hence handledEventsToo.
        Chrome.AddHandler(PointerPressedEvent, new PointerEventHandler(OnChromePointerPressed), true);
        HistoryTags.OverflowChanged += _ => UpdateExpandHistoryButton();
        AttachShadow(DropdownShadow);

        ActualThemeChanged += (_, _) =>
        {
            UpdateVisuals();
            if (Dropdown.IsOpen)
            {
                RefreshDropdown();
            }
        };
        Loaded += (_, _) => SearchHistory.Changed += OnHistoryChanged;
        Unloaded += (_, _) =>
        {
            SearchHistory.Changed -= OnHistoryChanged;
            _suggestTimer.Stop();
            _suggestCts?.Cancel();
        };
    }

    /// <summary>Raised with the trimmed keyword when the user submits a search.</summary>
    public event EventHandler<string>? QuerySubmitted;

    /// <summary>Raised when <see cref="IsEditing"/>, <see cref="IsExpanded"/> or the dropdown bounds change.</summary>
    public event EventHandler? StateChanged;

    /// <summary>True while the input has focus and the dropdown may show.</summary>
    public bool IsEditing => _editing;

    /// <summary>True when the box shows its active form: 430 wide, centered, pink border.</summary>
    public bool IsExpanded => _editing || _keepExpanded;

    /// <summary>Keeps the active form while not editing (the search result page shows its keyword this way).</summary>
    public bool KeepExpanded
    {
        get => _keepExpanded;
        set
        {
            if (_keepExpanded == value)
            {
                return;
            }
            _keepExpanded = value;
            UpdateVisuals();
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public string Text
    {
        get => Input.Text;
        set => Input.Text = value ?? string.Empty;
    }

    /// <summary>Focusable element outside the box that takes the focus when editing ends.</summary>
    public Control? FocusSink { get; set; }

    /// <summary>Elements that must stay clickable (excluded from window dragging): the box and the open dropdown.</summary>
    public IEnumerable<FrameworkElement> InteractiveElements
    {
        get
        {
            yield return Chrome;
            if (Dropdown.IsOpen)
            {
                yield return DropdownPanel;
            }
        }
    }

    /// <summary>True when the window point lies in the box or the open dropdown.</summary>
    public bool Contains(Point windowPoint)
    {
        foreach (var element in InteractiveElements)
        {
            if (element.ActualWidth <= 0)
            {
                continue;
            }
            var bounds = element.TransformToVisual(null).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            if (bounds.Contains(windowPoint))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Ends editing: closes the dropdown and moves the focus out of the input.</summary>
    public void EndEditing()
    {
        if (Input.FocusState != FocusState.Unfocused)
        {
            FocusSink?.Focus(FocusState.Programmatic);
        }
        SetEditing(false);
    }

    #region State

    private Brush Res(string key) => ThemeBrushes.Get(this, key);

    private void UpdateVisuals()
    {
        Chrome.Width = IsExpanded ? ActiveWidth : NormalWidth;
        if (IsExpanded)
        {
            Chrome.Background = Res("Bg1Brush");
            Chrome.BorderBrush = Res("BrandPinkBrush");
        }
        else
        {
            var fill = _pointerOver ? Res("GraphBgThickBrush") : Res("GraphBgRegularBrush");
            Chrome.Background = fill;
            Chrome.BorderBrush = Res("GraphBgRegularBrush");
        }
        ClearButton.Visibility = Input.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetEditing(bool editing)
    {
        if (_editing == editing)
        {
            return;
        }
        _editing = editing;
        if (editing)
        {
            _selectedIndex = -1;
            _historyExpanded = false;
            EnsureHotSearches();
            var term = Input.Text.Trim();
            if (term.Length > 0 && term != _suggestTerm)
            {
                _ = LoadSuggestionsAsync(term);
            }
        }
        else
        {
            _suggestTimer.Stop();
            _suggestCts?.Cancel();
        }
        UpdateVisuals();
        RefreshDropdown();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Submit(string keyword)
    {
        keyword = keyword.Trim();
        if (keyword.Length == 0)
        {
            return;
        }
        SearchHistory.Add(keyword);
        Input.Text = keyword;
        Input.SelectionStart = keyword.Length;
        EndEditing();
        QuerySubmitted?.Invoke(this, keyword);
    }

    /// <summary>True when the element belongs to the box or its dropdown.</summary>
    public bool IsWithin(DependencyObject? element)
    {
        while (element is not null)
        {
            if (ReferenceEquals(element, this) || ReferenceEquals(element, DropdownRoot))
            {
                return true;
            }
            element = VisualTreeHelper.GetParent(element);
        }
        return false;
    }

    #endregion

    #region Input events

    private void OnChromePointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (Input.FocusState == FocusState.Unfocused)
        {
            Input.Focus(FocusState.Pointer);
        }
        SetEditing(true);
    }

    private void OnPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _pointerOver = true;
        UpdateVisuals();
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        _pointerOver = false;
        UpdateVisuals();
    }

    private void OnInputGotFocus(object sender, RoutedEventArgs e) => SetEditing(true);

    private void OnInputLostFocus(object sender, RoutedEventArgs e)
    {
        if (XamlRoot is not null && IsWithin(FocusManager.GetFocusedElement(XamlRoot) as DependencyObject))
        {
            return;
        }
        SetEditing(false);
    }

    private void OnInputTextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateVisuals();
        if (!_editing)
        {
            return;
        }
        _selectedIndex = -1;
        _suggestTimer.Stop();
        if (Input.Text.Trim().Length == 0)
        {
            _suggestCts?.Cancel();
            RefreshDropdown();
        }
        else
        {
            _suggestTimer.Start();
        }
    }

    private void OnInputPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Enter:
                Submit(_selectedIndex >= 0 && _selectedIndex < _navKeywords.Count ? _navKeywords[_selectedIndex] : Input.Text);
                e.Handled = true;
                break;
            case VirtualKey.Escape:
                EndEditing();
                e.Handled = true;
                break;
            case VirtualKey.Down when Dropdown.IsOpen && _navRows.Count > 0:
                Select(_selectedIndex < 0 ? 0 : (_selectedIndex + 1) % _navRows.Count);
                e.Handled = true;
                break;
            case VirtualKey.Up when Dropdown.IsOpen && _navRows.Count > 0:
                Select(_selectedIndex <= 0 ? _navRows.Count - 1 : _selectedIndex - 1);
                e.Handled = true;
                break;
        }
    }

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        Input.Text = string.Empty;
        Input.Focus(FocusState.Programmatic);
    }

    private void OnSearchClick(object sender, RoutedEventArgs e) => Submit(Input.Text);

    #endregion

    #region Data

    private async Task LoadSuggestionsAsync(string term)
    {
        _suggestCts?.Cancel();
        if (term.Length == 0 || !_editing)
        {
            return;
        }
        var cts = _suggestCts = new CancellationTokenSource();
        try
        {
            var suggestions = await App.Bili.Search.GetSuggestionsAsync(term, cts.Token);
            if (cts.IsCancellationRequested || Input.Text.Trim() != term)
            {
                return;
            }
            _suggestions = suggestions;
            _suggestTerm = term;
            _selectedIndex = -1;
            RefreshDropdown();
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            AppLog.Write("search", $"loading suggestions failed: {ex.Message}");
        }
    }

    private void EnsureHotSearches()
    {
        if (s_hotSearchesLoading || DateTime.UtcNow - s_hotSearchesLoadedAt < HotSearchLifetime)
        {
            return;
        }
        _ = LoadHotSearchesAsync();
    }

    private async Task LoadHotSearchesAsync()
    {
        s_hotSearchesLoading = true;
        try
        {
            s_hotSearches = await App.Bili.Search.GetHotSearchAsync(HotSearchCount);
            s_hotSearchesLoadedAt = DateTime.UtcNow;
            if (_editing && Input.Text.Trim().Length == 0)
            {
                RefreshDropdown();
            }
        }
        catch (Exception ex)
        {
            AppLog.Write("search", $"loading hot searches failed: {ex.Message}");
        }
        finally
        {
            s_hotSearchesLoading = false;
        }
    }

    private void OnHistoryChanged()
    {
        if (_editing && Input.Text.Trim().Length == 0)
        {
            RefreshDropdown();
        }
    }

    #endregion

    #region Dropdown

    /// <summary>Rebuilds the dropdown for the current input and opens or closes it.</summary>
    private void RefreshDropdown()
    {
        _navRows.Clear();
        _navKeywords.Clear();
        if (!_editing)
        {
            Dropdown.IsOpen = false;
            return;
        }

        DropdownRoot.RequestedTheme = ActualTheme;
        bool open;
        if (Input.Text.Trim().Length == 0)
        {
            BuildHistory();
            BuildHotSearches();
            DefaultContent.Visibility = Visibility.Visible;
            SuggestList.Visibility = Visibility.Collapsed;
            open = true;
        }
        else
        {
            BuildSuggestions();
            DefaultContent.Visibility = Visibility.Collapsed;
            SuggestList.Visibility = Visibility.Visible;
            open = SuggestList.Children.Count > 0;
        }
        if (_selectedIndex >= _navRows.Count)
        {
            _selectedIndex = -1;
        }
        if (open && !Dropdown.IsOpen)
        {
            DropdownScroller.ChangeView(null, 0, null, true);
        }
        Dropdown.IsOpen = open;
    }

    private void BuildHistory()
    {
        HistoryTags.Children.Clear();
        var items = SearchHistory.Items;
        HistorySection.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var keyword in items)
        {
            HistoryTags.Children.Add(BuildHistoryTag(keyword));
        }
        HistoryTags.MaxRows = _historyExpanded ? 0 : HistoryCollapsedRows;
        UpdateExpandHistoryButton();
    }

    // Tag: 30 high, padding 7 10 8, 12px on graph_bg_thin, radius 4, text at most 96 wide; hover turns the text pink
    // and shows the delete cross at the top right corner.
    private FrameworkElement BuildHistoryTag(string keyword)
    {
        var text = new TextBlock
        {
            Text = keyword,
            MaxWidth = 96,
            FontSize = 12,
            LineHeight = 15,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Res("Text2Brush"),
        };
        var remove = new BiliIcon
        {
            Glyph = "HeaderSearchClear",
            Width = 16,
            Height = 16,
            Margin = new Thickness(0, -6, -6, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Foreground = Res("Text3Brush"),
            Visibility = Visibility.Collapsed,
        };
        HandCursor.Apply(remove);
        var tag = new Grid
        {
            Children =
            {
                new Border
                {
                    Height = 30,
                    Padding = new Thickness(10, 7, 10, 8),
                    Background = Res("GraphBgThinBrush"),
                    CornerRadius = new CornerRadius(4),
                    Child = text,
                },
                remove,
            },
        };
        HandCursor.Apply(tag);
        tag.PointerEntered += (_, _) =>
        {
            text.Foreground = Res("BrandPinkBrush");
            remove.Visibility = Visibility.Visible;
        };
        tag.PointerExited += (_, _) =>
        {
            text.Foreground = Res("Text2Brush");
            remove.Visibility = Visibility.Collapsed;
        };
        tag.Tapped += (_, _) => Submit(keyword);
        remove.Tapped += (_, e) =>
        {
            e.Handled = true;
            SearchHistory.Remove(keyword);
        };
        return tag;
    }

    private void UpdateExpandHistoryButton()
    {
        ExpandHistoryButton.Visibility = _historyExpanded || HistoryTags.HasOverflow ? Visibility.Visible : Visibility.Collapsed;
        ExpandHistoryText.Text = _historyExpanded ? "收起" : "展开更多";
        ExpandHistoryRotation.Angle = _historyExpanded ? -90 : 90;
    }

    private void BuildHotSearches()
    {
        HotGrid.Children.Clear();
        HotGrid.RowDefinitions.Clear();
        HotSection.Visibility = s_hotSearches.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        for (var i = 0; i < s_hotSearches.Count; i++)
        {
            if (i % 2 == 0)
            {
                HotGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(38) });
            }
            var row = BuildHotRow(s_hotSearches[i]);
            Grid.SetRow(row, i / 2);
            Grid.SetColumn(row, i % 2);
            HotGrid.Children.Add(row);
            AddNavRow(row, s_hotSearches[i].Keyword);
        }
    }

    // Row: 38 high, left padding 16; rank 15 wide 14px medium (top five text1, the rest text3), 7 apart from the
    // keyword (14px, one line); optional 新/热 icon 14 high; hover graph_bg_thick.
    private Grid BuildHotRow(HotSearchItem item)
    {
        var row = new Grid
        {
            Padding = new Thickness(16, 0, 10, 0),
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(22) },
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
            },
        };
        row.Children.Add(new TextBlock
        {
            Text = item.Position.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Width = 15,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.Medium,
            Foreground = Res(item.Position <= 5 ? "Text1Brush" : "Text3Brush"),
        });
        var keyword = new TextBlock
        {
            Text = item.ShowName,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 14,
            Foreground = Res("Text1Brush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
        };
        Grid.SetColumn(keyword, 1);
        row.Children.Add(keyword);
        if (item.IconUrl is { Length: > 0 } icon && Uri.TryCreate(icon, UriKind.Absolute, out var iconUri))
        {
            var image = new Image
            {
                Height = 14,
                Margin = new Thickness(4, 0, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Source = new BitmapImage(iconUri),
            };
            Grid.SetColumn(image, 2);
            row.Children.Add(image);
        }
        // The keyword column shrinks before the icon does.
        keyword.MaxWidth = 210 - 16 - 10 - 22 - (item.IconUrl is { Length: > 0 } ? 40 : 0);
        return row;
    }

    private void BuildSuggestions()
    {
        SuggestList.Children.Clear();
        if (_suggestTerm != Input.Text.Trim())
        {
            return;
        }
        foreach (var suggestion in _suggestions)
        {
            var text = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 14,
                Foreground = Res("Text1Brush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
            };
            HighlightedText.Apply(text, suggestion.Segments.Count > 0 ? suggestion.Segments : [new TextSegment(suggestion.Text, false)]);
            var row = new Grid { Height = 32, Padding = new Thickness(16, 0, 16, 0), Children = { text } };
            SuggestList.Children.Add(row);
            AddNavRow(row, suggestion.Value);
        }
    }

    private void AddNavRow(Grid row, string keyword)
    {
        var index = _navRows.Count;
        _navRows.Add(row);
        _navKeywords.Add(keyword);
        row.Background = new SolidColorBrush(Colors.Transparent);
        HandCursor.Apply(row);
        row.PointerEntered += (_, _) => row.Background = Res("GraphBgThickBrush");
        row.PointerExited += (_, _) =>
        {
            if (index != _selectedIndex)
            {
                row.Background = new SolidColorBrush(Colors.Transparent);
            }
        };
        row.Tapped += (_, _) => Submit(keyword);
        if (index == _selectedIndex)
        {
            row.Background = Res("GraphBgThickBrush");
        }
    }

    private void Select(int index)
    {
        if (_selectedIndex >= 0 && _selectedIndex < _navRows.Count)
        {
            _navRows[_selectedIndex].Background = new SolidColorBrush(Colors.Transparent);
        }
        _selectedIndex = index;
        var row = _navRows[index];
        row.Background = Res("GraphBgThickBrush");
        row.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
    }

    private void OnClearHistoryClick(object sender, RoutedEventArgs e) => SearchHistory.Clear();

    private void OnExpandHistoryClick(object sender, RoutedEventArgs e)
    {
        _historyExpanded = !_historyExpanded;
        HistoryTags.MaxRows = _historyExpanded ? 0 : HistoryCollapsedRows;
        UpdateExpandHistoryButton();
    }

    // 清空 turns brand blue on hover, 展开更多 turns text2.
    private void OnLinkPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        var button = (Button)sender;
        var brush = Res(ReferenceEquals(button, ClearHistoryButton) ? "BrandBlueBrush" : "Text2Brush");
        button.Foreground = brush;
        if (ReferenceEquals(button, ExpandHistoryButton))
        {
            ExpandHistoryText.Foreground = brush;
        }
    }

    private void OnLinkPointerExited(object sender, PointerRoutedEventArgs e)
    {
        var button = (Button)sender;
        button.ClearValue(ForegroundProperty);
        ExpandHistoryText.ClearValue(TextBlock.ForegroundProperty);
    }

    private void OnDropdownOpened(object? sender, object e) => StateChanged?.Invoke(this, EventArgs.Empty);

    private void OnDropdownClosed(object? sender, object e) => StateChanged?.Invoke(this, EventArgs.Empty);

    private void OnDropdownSizeChanged(object sender, SizeChangedEventArgs e) => StateChanged?.Invoke(this, EventArgs.Empty);

    // Panel shadow: 0 10px 30px rgba(0,0,0,.1).
    private static void AttachShadow(FrameworkElement host)
    {
        var compositor = ElementCompositionPreview.GetElementVisual(host).Compositor;
        var shadow = compositor.CreateDropShadow();
        shadow.BlurRadius = 30;
        shadow.Opacity = 0.1f;
        shadow.Color = Colors.Black;
        shadow.Offset = new Vector3(0, 10, 0);
        var sprite = compositor.CreateSpriteVisual();
        sprite.Shadow = shadow;
        ElementCompositionPreview.SetElementChildVisual(host, sprite);
        host.SizeChanged += (_, e) => sprite.Size = new Vector2((float)e.NewSize.Width, (float)e.NewSize.Height);
    }

    #endregion
}
