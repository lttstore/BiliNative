using BiliNative.App.Player.Controls;
using BiliNative.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;

namespace BiliNative.App.Controls;

/// <summary>
/// Shows pictures in a <see cref="PictureLightbox"/> over the whole window of an element, in a popup like
/// <see cref="BiliDialog"/>: Esc closes, ← and → move between the pictures.
/// </summary>
internal static class PicturePreview
{
    public static void Show(FrameworkElement anchor, IReadOnlyList<CommentPicture> pictures, int index)
    {
        if (anchor.XamlRoot is not { } root || pictures.Count == 0)
        {
            return;
        }

        // Keys go back to where they went before once the preview closes.
        var previous = FocusManager.GetFocusedElement(root);
        var lightbox = new PictureLightbox();
        // The host takes the keyboard focus so the keys reach the lightbox, which itself is not a tab stop.
        var host = new ContentControl
        {
            Content = lightbox,
            IsTabStop = true,
            UseSystemFocusVisuals = false,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            RequestedTheme = anchor.ActualTheme,
            Width = root.Size.Width,
            Height = root.Size.Height,
        };
        var popup = new Popup { XamlRoot = root, Child = host };

        void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
        {
            host.Width = sender.Size.Width;
            host.Height = sender.Size.Height;
        }

        host.KeyDown += (_, e) =>
        {
            lightbox.HandleKey(e.Key);
            e.Handled = true;
        };
        lightbox.Closed += (_, _) => ModalLayer.NotifyClosed(root);
        // The lightbox collapses itself once its fade-out has finished.
        lightbox.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) =>
        {
            if (lightbox.Visibility == Visibility.Collapsed && popup.IsOpen)
            {
                root.Changed -= OnRootChanged;
                popup.IsOpen = false;
                popup.Child = null;
                (previous as Control)?.Focus(FocusState.Programmatic);
            }
        });

        root.Changed += OnRootChanged;
        popup.IsOpen = true;
        ModalLayer.NotifyOpened(root);
        lightbox.Show(pictures, index);
        host.Focus(FocusState.Programmatic);
    }
}
