using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace BiliNative.App.Player.Subtitles;

/// <summary>Content of the control bar's subtitle popup: on/off for this player, display mode, link to the settings.</summary>
public sealed partial class SubtitleMenu : UserControl
{
    private static readonly SolidColorBrush Normal = new(Microsoft.UI.Colors.White);

    public SubtitleMenu()
    {
        InitializeComponent();
    }

    /// <summary>The switch was flipped by the user; the argument is the new state.</summary>
    public event Action<bool>? ActiveChanged;

    /// <summary>A display mode (<c>original</c>, <c>translation</c>, <c>bilingual</c>) was picked.</summary>
    public event Action<string>? DisplayModeSelected;

    public event Action? SettingsRequested;

    /// <param name="canActivate">Whether the switch can be turned on (the feature is set up and the media allows it).</param>
    /// <param name="status">One line under the switch: what is used, what is missing, or what failed.</param>
    /// <param name="displayMode">Current mode, or null when translation is off and only the original exists.</param>
    internal void Update(bool active, bool canActivate, string status, string? displayMode)
    {
        ActiveSwitch.IsChecked = active;
        ActiveSwitch.IsEnabled = canActivate || active;
        ActiveSwitch.Opacity = ActiveSwitch.IsEnabled ? 1 : 0.4;
        StatusText.Text = status;
        StatusText.Visibility = string.IsNullOrEmpty(status) ? Visibility.Collapsed : Visibility.Visible;
        DisplaySection.Visibility = displayMode is null ? Visibility.Collapsed : Visibility.Visible;
        var primary = (Brush)Resources["PlayerPrimaryBrush"];
        foreach (var button in new[] { DisplayOriginalButton, DisplayTranslationButton, DisplayBilingualButton })
        {
            button.Foreground = (string)button.Tag == displayMode ? primary : Normal;
        }
    }

    private void OnActiveSwitchClick(object sender, RoutedEventArgs e) => ActiveChanged?.Invoke(ActiveSwitch.IsChecked == true);

    private void OnDisplayClick(object sender, RoutedEventArgs e) => DisplayModeSelected?.Invoke((string)((Button)sender).Tag);

    private void OnSettingsClick(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke();
}
