using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace BiliNative.App.Controls;

/// <summary>
/// Ranking position at the top left corner of a ranking card: 40.5x30 tab with a white 16px number,
/// gold / silver / bronze for the first three places.
/// </summary>
public sealed partial class RankBadge : UserControl
{
    private static readonly SolidColorBrush Gold = new(Color.FromArgb(0xFF, 0xFF, 0xB1, 0x12));
    private static readonly SolidColorBrush Silver = new(Color.FromArgb(0xFF, 0xA3, 0xAE, 0xC0));
    private static readonly SolidColorBrush Bronze = new(Color.FromArgb(0xFF, 0xE0, 0x96, 0x62));
    private static readonly SolidColorBrush Other = new(Color.FromArgb(0xB3, 0x18, 0x19, 0x1C));

    private readonly Border _tab = new()
    {
        Width = 40.5,
        Height = 30,
        CornerRadius = new CornerRadius(6, 0, 6, 0),
    };

    private readonly TextBlock _number = new()
    {
        FontSize = 16,
        FontWeight = FontWeights.SemiBold,
        Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private int _rank;

    public RankBadge()
    {
        IsHitTestVisible = false;
        _tab.Child = _number;
        Content = _tab;
    }

    public int Rank
    {
        get => _rank;
        set
        {
            _rank = value;
            _number.Text = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            _tab.Background = value switch
            {
                1 => Gold,
                2 => Silver,
                3 => Bronze,
                _ => Other,
            };
        }
    }
}
