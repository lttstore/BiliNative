using BiliNative.Network.Models;
using Microsoft.UI.Xaml.Controls;

namespace BiliNative.App.Pages.Home;

/// <summary>Home 影视 tab.</summary>
public sealed partial class HomePgcPage : Page
{
    public HomePgcPage()
    {
        InitializeComponent();
        Tab.Kind = PgcTabKind.Cinema;
    }
}
