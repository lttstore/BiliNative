using BiliNative.App.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace BiliNative.App.Pages.Mine;

/// <summary>In-page search box of the 我的 tabs. <see cref="QueryConfirmed"/> fires on Enter, on the search icon and when cleared.</summary>
public sealed partial class MineSearchBox : UserControl
{
    public MineSearchBox()
    {
        InitializeComponent();
    }

    public event EventHandler<string>? QueryConfirmed;

    public string PlaceholderText
    {
        get => Input.PlaceholderText;
        set => Input.PlaceholderText = value;
    }

    public void Clear()
    {
        if (Input.Text.Length > 0)
        {
            Input.Text = "";
        }
    }

    private void OnGotFocus(object sender, RoutedEventArgs e)
        => Frame.BorderBrush = ThemeBrushes.Get(this, "BrandPinkBrush");

    private void OnLostFocus(object sender, RoutedEventArgs e)
        => Frame.BorderBrush = ThemeBrushes.Get(this, "LineRegularBrush");

    private void OnTextChanged(object sender, TextChangedEventArgs e)
        => ClearButton.Visibility = Input.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            Confirm();
        }
    }

    private void OnSearchClick(object sender, RoutedEventArgs e) => Confirm();

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        Input.Text = "";
        Confirm();
    }

    private void Confirm() => QueryConfirmed?.Invoke(this, Input.Text.Trim());
}
