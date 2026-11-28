using Microsoft.UI.Xaml.Controls;

namespace BiliNative.App.Controls;

public sealed partial class EmptyState : UserControl
{
    public EmptyState()
    {
        InitializeComponent();
        Text = "今天真是寂寞如雪啊~";
    }

    public string Text
    {
        get => Caption.Text;
        set => Caption.Text = value;
    }
}
