using System.Globalization;
using BiliNative.App.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace BiliNative.App.Player.Controls;

/// <summary>投币 dialog: 1 or 2 coins (2 only while none was given to an original work), 同时点赞 and the balance.</summary>
public sealed partial class CoinDialog : UserControl
{
    private int _maxCount = 1;
    private int _count = 1;
    private double _balance;
    private bool _busy;
    private readonly HashSet<Border> _hovered = [];

    public CoinDialog()
    {
        InitializeComponent();
        ThemeBrushes.Track(this, () => Refresh());
        // Hidden while a tile is hovered: no PointerExited follows, so settle the coins here
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) =>
        {
            if (Visibility == Visibility.Collapsed)
            {
                _hovered.Clear();
                OneCoins.Reset();
                TwoCoins.Reset();
            }
        });
    }

    /// <summary>「确认投币」 with the chosen count and whether to like as well.</summary>
    public event EventHandler<(int Count, bool AlsoLike)>? Confirmed;

    public event EventHandler? CloseRequested;

    /// <param name="maxCount">Coins that may still be given (1 or 2); the larger count is preselected.</param>
    /// <param name="balance">The account's coins.</param>
    public void Show(int maxCount, double balance)
    {
        _maxCount = Math.Clamp(maxCount, 1, 2);
        _count = _maxCount;
        _balance = balance;
        _busy = false;
        LikeCheck.IsChecked = true;
        TwoTile.Visibility = _maxCount == 2 ? Visibility.Visible : Visibility.Collapsed;
        Refresh();
        PlaySelected();
    }

    /// <summary>Disables 确认投币 while the request runs.</summary>
    public void SetBusy(bool busy)
    {
        _busy = busy;
        Refresh();
    }

    /// <summary>W inside the dialog confirms, as in the official client.</summary>
    public void Confirm()
    {
        if (CanConfirm)
        {
            Confirmed?.Invoke(this, (_count, LikeCheck.IsChecked == true));
        }
    }

    private bool CanConfirm => !_busy && _count <= _balance;

    private void Refresh()
    {
        CountRun.Text = $"{_count}个";
        BalanceText.Text = _balance.ToString("0.#", CultureInfo.InvariantCulture);
        BalanceHint.Text = _count > _balance ? "硬币余额不足" : "余额充足，可以投币";
        StyleTile(OneTile, 1);
        StyleTile(TwoTile, 2);
        ConfirmButton.IsEnabled = CanConfirm;
        ConfirmButton.Background = ThemeBrushes.Get(this, CanConfirm ? "BrandPinkBrush" : "Text3Brush");
    }

    private void StyleTile(Border tile, int count)
    {
        HandCursor.SetIsEnabled(tile, true);
        if (count == _count)
        {
            tile.Background = ThemeBrushes.Get(this, "Bg2FloatBrush");
            tile.BorderBrush = ThemeBrushes.Get(this, "BrandPinkBrush");
        }
        else
        {
            tile.Background = ThemeBrushes.Get(this, _hovered.Contains(tile) ? "GraphBgRegularBrush" : "Bg2FloatBrush");
            tile.BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
    }

    private void OnTileTapped(object sender, TappedRoutedEventArgs e)
    {
        var count = int.Parse((string)((Border)sender).Tag, CultureInfo.InvariantCulture);
        if (count == _count)
        {
            return;
        }
        _count = count;
        Refresh();
        PlaySelected();
    }

    private void PlaySelected() => (_count == 2 ? TwoCoins : OneCoins).Play();

    private CoinTumble CoinsOf(Border tile) => tile == TwoTile ? TwoCoins : OneCoins;

    private void OnTilePointerEntered(object sender, PointerRoutedEventArgs e)
    {
        var tile = (Border)sender;
        _hovered.Add(tile);
        CoinsOf(tile).SetHover(true);
        Refresh();
    }

    private void OnTilePointerExited(object sender, PointerRoutedEventArgs e)
    {
        var tile = (Border)sender;
        _hovered.Remove(tile);
        CoinsOf(tile).SetHover(false);
        Refresh();
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e) => Confirm();

    private void OnCloseClick(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);
}
