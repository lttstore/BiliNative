using BiliNative.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System;

namespace BiliNative.App.Player.Controls;

/// <summary>
/// Large preview of a comment's pictures over the whole player window: the picture fits 90% of the window on a dark
/// mask, with a close button and, for several pictures, arrows and an "n / total" indicator. The window forwards the
/// keys to <see cref="HandleKey"/> while the preview is open.
/// </summary>
internal sealed partial class PictureLightbox : UserControl
{
    /// <summary>Share of the window the picture may take in each direction.</summary>
    private const double FitRatio = 0.9;

    private static readonly TimeSpan FadeDuration = TimeSpan.FromMilliseconds(150);

    private IReadOnlyList<CommentPicture> _pictures = [];
    private int _index;
    private BitmapImage? _original;
    private Storyboard? _fade;

    public PictureLightbox() => InitializeComponent();

    /// <summary>The preview is shown and takes the input; false again as soon as it starts to fade out.</summary>
    public bool IsOpen { get; private set; }

    /// <summary>Raised when the preview stops taking the input.</summary>
    public event EventHandler? Closed;

    /// <summary>Opens the preview on the picture at <paramref name="index"/>.</summary>
    public void Show(IReadOnlyList<CommentPicture> pictures, int index)
    {
        if (pictures.Count == 0)
        {
            return;
        }
        _pictures = pictures;
        _index = Math.Clamp(index, 0, pictures.Count - 1);
        IsOpen = true;
        IsHitTestVisible = true;
        Visibility = Visibility.Visible;
        ShowCurrent();
        FadeTo(1, null);
    }

    /// <param name="animate">Fade out; false removes the preview at once.</param>
    public void Close(bool animate = true)
    {
        if (!IsOpen)
        {
            return;
        }
        IsOpen = false;
        // The fading mask must not swallow clicks meant for the window underneath.
        IsHitTestVisible = false;
        if (animate)
        {
            FadeTo(0, Release);
        }
        else
        {
            _fade?.Stop();
            _fade = null;
            Root.Opacity = 0;
            Release();
        }
        Closed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Esc closes; ← and → move between the pictures.</summary>
    public void HandleKey(VirtualKey key)
    {
        switch (key)
        {
            case VirtualKey.Escape:
                Close();
                break;
            case VirtualKey.Left:
                Move(-1);
                break;
            case VirtualKey.Right:
                Move(1);
                break;
        }
    }

    /// <summary>Steps through the pictures, wrapping around at both ends.</summary>
    private void Move(int step)
    {
        if (!IsOpen || _pictures.Count < 2)
        {
            return;
        }
        _index = (_index + step + _pictures.Count) % _pictures.Count;
        ShowCurrent();
    }

    private void ShowCurrent()
    {
        var picture = _pictures[_index];
        Thumbnail.Source = Uri.TryCreate(picture.Url, UriKind.Absolute, out var thumbnail) ? new BitmapImage(thumbnail) : null;
        Original.Opacity = 0;
        _original = null;
        if (Uri.TryCreate(picture.OriginalUrl, UriKind.Absolute, out var original))
        {
            _original = new BitmapImage();
            _original.ImageOpened += OnOriginalOpened;
            _original.UriSource = original;
        }
        Original.Source = _original;

        var several = _pictures.Count > 1;
        PreviousButton.Visibility = NextButton.Visibility = Indicator.Visibility = several ? Visibility.Visible : Visibility.Collapsed;
        IndicatorText.Text = $"{_index + 1} / {_pictures.Count}";
        FitFrame();
    }

    private void OnOriginalOpened(object sender, RoutedEventArgs e)
    {
        // A picture left behind by ← / → may still finish loading.
        if (ReferenceEquals(sender, _original))
        {
            Original.Opacity = 1;
            Thumbnail.Source = null;
        }
    }

    /// <summary>
    /// Sizes the frame to the original's aspect ratio within the window share, never beyond the original's own size;
    /// the thumbnail is stretched to the same frame, so the swap to the original does not move anything.
    /// </summary>
    private void FitFrame()
    {
        if (_pictures.Count == 0 || Root.ActualWidth <= 0 || Root.ActualHeight <= 0)
        {
            return;
        }
        var maxWidth = Root.ActualWidth * FitRatio;
        var maxHeight = Root.ActualHeight * FitRatio;
        var picture = _pictures[_index];
        if (picture.Width > 0 && picture.Height > 0)
        {
            var scale = Math.Min(1, Math.Min(maxWidth / picture.Width, maxHeight / picture.Height));
            PictureFrame.Width = picture.Width * scale;
            PictureFrame.Height = picture.Height * scale;
        }
        else
        {
            // Unknown size: the pictures take their own, limited to the window share.
            PictureFrame.Width = PictureFrame.Height = double.NaN;
        }
        PictureFrame.MaxWidth = maxWidth;
        PictureFrame.MaxHeight = maxHeight;
    }

    private void FadeTo(double opacity, Action? completed)
    {
        // Stopping a storyboard drops its value, so the current opacity is kept as the starting point.
        var current = Root.Opacity;
        _fade?.Stop();
        Root.Opacity = current;

        var animation = new DoubleAnimation { To = opacity, Duration = FadeDuration };
        Storyboard.SetTarget(animation, Root);
        Storyboard.SetTargetProperty(animation, "Opacity");
        var fade = new Storyboard();
        fade.Children.Add(animation);
        fade.Completed += (_, _) =>
        {
            // A fade started meanwhile has taken over.
            if (!ReferenceEquals(_fade, fade))
            {
                return;
            }
            Root.Opacity = opacity;
            fade.Stop();
            _fade = null;
            completed?.Invoke();
        };
        _fade = fade;
        fade.Begin();
    }

    private void Release()
    {
        Visibility = Visibility.Collapsed;
        Thumbnail.Source = null;
        Original.Source = null;
        _original = null;
        _pictures = [];
    }

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e) => FitFrame();

    private void OnMaskTapped(object sender, TappedRoutedEventArgs e)
    {
        // Taps on the picture and the buttons bubble up here as well.
        if (ReferenceEquals(e.OriginalSource, Root))
        {
            Close();
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnPreviousClick(object sender, RoutedEventArgs e) => Move(-1);

    private void OnNextClick(object sender, RoutedEventArgs e) => Move(1);
}
