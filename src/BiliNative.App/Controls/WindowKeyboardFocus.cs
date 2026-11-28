using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using VirtualKey = Windows.System.VirtualKey;

namespace BiliNative.App.Controls;

/// <summary>
/// Keeps a window's keyboard with its own key handling: while the window is active the keyboard focus is either in a
/// text entry the user is typing in, or on <c>home</c>, the element under which the window's key handlers listen.
/// </summary>
/// <remarks>
/// The focus is brought back to <c>home</c> when the window is activated without any element focused, when the focused
/// element goes away and leaves no focus behind, when the user clicks outside the control that owns the text entry being
/// typed in, and when Escape reaches a text entry that does not use it. A modal popup open over the window keeps the
/// focus it has.
/// </remarks>
internal sealed class WindowKeyboardFocus
{
    private readonly Window _window;
    private readonly Control _home;
    private readonly DispatcherQueue _dispatcher;
    private bool _active;
    private bool _checkQueued;
    private int _modalPopups;
    private UIElement? _composingEntry;
    private bool _composing;
    private UIElement? _leftEntry;

    /// <param name="window">The window whose keyboard is kept.</param>
    /// <param name="home">
    /// Focusable element that holds the keyboard when nothing else should; the window's key handlers listen on it or
    /// on one of its ancestors.
    /// </param>
    public WindowKeyboardFocus(Window window, Control home)
    {
        _window = window;
        _home = home;
        _dispatcher = window.DispatcherQueue;

        window.Activated += OnActivated;
        // Registered after the window's own handlers, so they see the key before the focus moves.
        if (window.Content is UIElement content)
        {
            content.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnKeyDown), true);
            content.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnPointerPressed), true);
            content.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnPointerReleased), true);
        }
        FocusManager.GotFocus += OnFocusChanged;
        FocusManager.LostFocus += OnFocusChanged;
        ModalLayer.Changed += OnModalChanged;
    }

    /// <summary>
    /// True while the keyboard belongs to a text entry of this window: a text box, rich edit box or password box has
    /// the focus, or an input method is composing text in one.
    /// </summary>
    public bool IsTextEntryFocused
        => _composing || IsTextEntry(Root is { } root ? FocusManager.GetFocusedElement(root) : null);

    /// <summary>True for the elements that take typed text, the inner box of composite inputs included.</summary>
    private static bool IsTextEntry(object? element) => element is TextBox or RichEditBox or PasswordBox;

    /// <summary>Gives the keyboard back to the window's own key handling.</summary>
    private void ReturnFocus(FocusState state = FocusState.Programmatic)
    {
        if (_modalPopups == 0)
        {
            _home.Focus(state);
        }
    }

    private XamlRoot? Root => _home.XamlRoot;

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        _active = args.WindowActivationState != WindowActivationState.Deactivated;
        if (_active)
        {
            // The framework restores the window's last focus during activation; whatever it leaves is checked after.
            QueueCheck();
        }
    }

    private void OnModalChanged(XamlRoot root, bool opened)
    {
        if (root.Equals(Root))
        {
            _modalPopups = Math.Max(0, _modalPopups + (opened ? 1 : -1));
            if (!opened)
            {
                QueueCheck();
            }
        }
    }

    private void OnFocusChanged(object? sender, FocusManagerGotFocusEventArgs args)
    {
        TrackComposition(args.NewFocusedElement);
        QueueCheck();
    }

    private void OnFocusChanged(object? sender, FocusManagerLostFocusEventArgs args) => QueueCheck();

    /// <summary>Looks at the focus once the framework has finished moving it.</summary>
    private void QueueCheck()
    {
        if (!_active || _checkQueued)
        {
            return;
        }
        _checkQueued = true;
        _dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            _checkQueued = false;
            if (_active && Root is { } root && FocusManager.GetFocusedElement(root) is null)
            {
                ReturnFocus();
            }
        });
    }

    /// <summary>Follows the input method composition of the focused text entry of this window.</summary>
    private void TrackComposition(object? focused)
    {
        if (ReferenceEquals(focused, _composingEntry))
        {
            return;
        }
        if (focused is UIElement element && Root is { } root && !ReferenceEquals(element.XamlRoot, root))
        {
            return;
        }
        switch (_composingEntry)
        {
            case TextBox box:
                box.TextCompositionStarted -= OnCompositionStarted;
                box.TextCompositionEnded -= OnCompositionEnded;
                break;
            case RichEditBox box:
                box.TextCompositionStarted -= OnRichCompositionStarted;
                box.TextCompositionEnded -= OnRichCompositionEnded;
                break;
        }
        _composing = false;
        _composingEntry = focused as UIElement;
        switch (_composingEntry)
        {
            case TextBox box:
                box.TextCompositionStarted += OnCompositionStarted;
                box.TextCompositionEnded += OnCompositionEnded;
                break;
            case RichEditBox box:
                box.TextCompositionStarted += OnRichCompositionStarted;
                box.TextCompositionEnded += OnRichCompositionEnded;
                break;
            default:
                _composingEntry = null;
                break;
        }
    }

    private void OnCompositionStarted(TextBox sender, TextCompositionStartedEventArgs args) => _composing = true;

    private void OnCompositionEnded(TextBox sender, TextCompositionEndedEventArgs args) => _composing = false;

    private void OnRichCompositionStarted(RichEditBox sender, TextCompositionStartedEventArgs args) => _composing = true;

    private void OnRichCompositionEnded(RichEditBox sender, TextCompositionEndedEventArgs args) => _composing = false;

    /// <summary>Escape that no text entry used ends the typing.</summary>
    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape && !e.Handled && !_composing && IsTextEntryFocused)
        {
            ReturnFocus();
            e.Handled = true;
        }
    }

    /// <summary>
    /// A click outside the control that owns the focused text entry ends the typing. A click that moves the focus
    /// itself, onto another input or a focusable control, is left to do so: the focus is looked at once the click is
    /// over, after the framework has given the text entry the focus back as it does when the button is released.
    /// </summary>
    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _leftEntry = Root is { } root && FocusManager.GetFocusedElement(root) is UIElement entry && IsTextEntry(entry)
            && !IsWithin(e.OriginalSource as DependencyObject, OwnerOf(entry))
            ? entry
            : null;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_leftEntry is not { } entry)
        {
            return;
        }
        _leftEntry = null;
        _dispatcher.TryEnqueue(() =>
        {
            if (Root is { } root && ReferenceEquals(FocusManager.GetFocusedElement(root), entry))
            {
                ReturnFocus(FocusState.Pointer);
            }
        });
    }

    /// <summary>
    /// The control a text entry belongs to: the nearest user control around it, which holds the entry's own buttons
    /// and popups, or the entry itself when it stands alone in the window content.
    /// </summary>
    private DependencyObject OwnerOf(UIElement entry)
    {
        for (var node = VisualTreeHelper.GetParent(entry); node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (ReferenceEquals(node, _window.Content) || node is Page)
            {
                break;
            }
            if (node is UserControl)
            {
                return node;
            }
        }
        return entry;
    }

    private static bool IsWithin(DependencyObject? element, DependencyObject ancestor)
    {
        for (; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (ReferenceEquals(element, ancestor))
            {
                return true;
            }
        }
        return false;
    }
}
