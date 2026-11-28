using BiliNative.App.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;

namespace BiliNative.App.Controls;

/// <summary>Placeholder of a <see cref="SearchUserCard"/> while its data loads: avatar disc, name bar and two text bars.</summary>
internal sealed partial class SearchUserSkeleton : UserControl
{
    public SearchUserSkeleton()
    {
        var avatar = new Ellipse { Width = 68, Height = 68, Fill = SkeletonShimmer.Brush };
        var lines = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 8,
            Children = { Bar(120, 18), Bar(180, 14), Bar(240, 14) },
        };
        Grid.SetColumn(lines, 1);
        Content = new Grid
        {
            Height = 88,
            Padding = new Thickness(0, 10, 0, 10),
            ColumnSpacing = 16,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
            },
            Children = { avatar, lines },
        };
    }

    private static Border Bar(double width, double height) => new()
    {
        Width = width,
        Height = height,
        HorizontalAlignment = HorizontalAlignment.Left,
        CornerRadius = new CornerRadius(4),
        Background = SkeletonShimmer.Brush,
    };
}

/// <summary>Element factory for ItemsRepeater that pools user cards and their skeletons separately.</summary>
internal sealed class SearchUserCardFactory(Action<SearchUserItem> invoked, Action<SearchUserItem> followRequested) : IElementFactory
{
    private readonly Stack<SearchUserCard> _cards = new();
    private readonly Stack<SearchUserSkeleton> _skeletons = new();

    public UIElement GetElement(ElementFactoryGetArgs args)
    {
        if (args.Data is SearchUserItem item)
        {
            if (!_cards.TryPop(out var card))
            {
                card = new SearchUserCard();
                card.Invoked += invoked;
                card.FollowRequested += followRequested;
            }
            card.Bind(item);
            return card;
        }
        return _skeletons.TryPop(out var skeleton) ? skeleton : new SearchUserSkeleton();
    }

    public void RecycleElement(ElementFactoryRecycleArgs args)
    {
        switch (args.Element)
        {
            case SearchUserCard card:
                card.Unbind();
                _cards.Push(card);
                break;
            case SearchUserSkeleton skeleton:
                _skeletons.Push(skeleton);
                break;
        }
    }
}
