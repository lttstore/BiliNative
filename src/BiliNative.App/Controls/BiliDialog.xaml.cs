using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;

namespace BiliNative.App.Controls;

public enum DialogConfirmKind
{
    Pink,
    Danger,
}

/// <summary>Modal dialog in the style of the client's vui_dialog / i_dialog, shown in a popup over the whole window.</summary>
public sealed partial class BiliDialog : UserControl
{
    private TaskCompletionSource<bool>? _result;
    private Popup? _popup;
    private XamlRoot? _root;

    public BiliDialog()
    {
        InitializeComponent();
    }

    public string Title
    {
        set => TitleText.Text = value;
    }

    public string? Message
    {
        set
        {
            MessageText.Text = value ?? "";
            MessageText.Visibility = string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    public UIElement? Body
    {
        set
        {
            BodyHost.Content = value;
            BodyHost.Visibility = value is null ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    public double DialogWidth
    {
        set => Card.Width = value;
    }

    public string CancelText
    {
        set => CancelButton.Content = value;
    }

    public string ConfirmText
    {
        set => ConfirmButton.Content = value;
    }

    public bool IsConfirmEnabled
    {
        get => ConfirmButton.IsEnabled;
        set => ConfirmButton.IsEnabled = value;
    }

    public DialogConfirmKind ConfirmKind
    {
        set => ConfirmButton.Style = (Style)(value == DialogConfirmKind.Danger
            ? Resources["BiliDangerButtonStyle"]
            : Resources["BiliPinkButtonStyle"]);
    }

    /// <summary>Confirmation dialog (320 wide) with a cancel button and a danger or pink confirm button.</summary>
    public static Task<bool> ConfirmAsync(
        FrameworkElement anchor,
        string title,
        string confirmText,
        string? message = null,
        DialogConfirmKind kind = DialogConfirmKind.Danger)
    {
        var dialog = new BiliDialog
        {
            Title = title,
            Message = message,
            DialogWidth = 320,
            ConfirmText = confirmText,
            ConfirmKind = kind,
        };
        return dialog.ShowAsync(anchor);
    }

    public Task<bool> ShowAsync(FrameworkElement anchor)
    {
        _result = new TaskCompletionSource<bool>();
        _root = anchor.XamlRoot;
        RequestedTheme = anchor.ActualTheme;
        Width = _root.Size.Width;
        Height = _root.Size.Height;

        _popup = new Popup { XamlRoot = _root, Child = this };
        _root.Changed += OnRootChanged;
        _popup.IsOpen = true;
        ModalLayer.NotifyOpened(_root);
        Focus(FocusState.Programmatic);
        return _result.Task;
    }

    private void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        Width = sender.Size.Width;
        Height = sender.Size.Height;
    }

    private void Complete(bool accepted)
    {
        if (_popup is null)
        {
            return;
        }
        _popup.IsOpen = false;
        _popup.Child = null;
        _popup = null;
        if (_root is not null)
        {
            _root.Changed -= OnRootChanged;
            ModalLayer.NotifyClosed(_root);
        }
        _result?.TrySetResult(accepted);
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e) => Complete(true);

    private void OnCancelClick(object sender, RoutedEventArgs e) => Complete(false);

    private void OnMaskPressed(object sender, PointerRoutedEventArgs e) => Complete(false);

    private void OnCardPressed(object sender, PointerRoutedEventArgs e) => e.Handled = true;

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape)
        {
            Complete(false);
            e.Handled = true;
        }
    }
}
