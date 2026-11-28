using BiliNative.Network.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace BiliNative.App.Controls;

/// <summary>Renders search markup: keyword matches in the search keyword colour rgb(242,93,142), the rest unchanged.</summary>
internal static class HighlightedText
{
    public static void Apply(TextBlock block, IEnumerable<TextSegment> segments)
    {
        block.Inlines.Clear();
        foreach (var segment in segments)
        {
            var run = new Run { Text = segment.Text };
            if (segment.IsHighlighted)
            {
                run.Foreground = (Brush)Application.Current.Resources["SearchKeywordBrush"];
            }
            block.Inlines.Add(run);
        }
    }
}
