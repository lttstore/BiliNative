using BiliNative.Network.Models;
using Microsoft.UI.Xaml.Controls;

namespace BiliNative.App.Pages.Home;

/// <summary>Home 追番 tab.</summary>
public sealed partial class HomeBangumiPage : Page
{
    public HomeBangumiPage()
    {
        InitializeComponent();
        Tab.Kind = PgcTabKind.Bangumi;
    }
}
