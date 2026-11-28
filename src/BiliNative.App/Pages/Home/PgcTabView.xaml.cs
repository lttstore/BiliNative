using BiliNative.App.Controls;
using BiliNative.App.Models;
using BiliNative.Network.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BiliNative.App.Pages.Home;

/// <summary>
/// Content of the home 追番 / 影视 tabs: one-row sections (我的追番 / 我的追剧 while signed in, the recommend rows) and the
/// 猜你喜欢 grid that loads further pages. Sections come with the first 猜你喜欢 page, so one retry reloads both.
/// </summary>
internal sealed partial class PgcTabView : UserControl
{
    private const int FeedSkeletonCount = 10;
    private const double SectionSpacing = 40;

    private readonly List<Section> _sections = [];

    public PgcTabView()
    {
        InitializeComponent();
        FeedGrid.SkeletonCount = FeedSkeletonCount;
        Loaded += OnLoaded;
        SizeChanged += (_, _) => UpdateSections();
    }

    public PgcTabKind Kind { get; set; }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!FeedGrid.HasList)
        {
            FeedGrid.LogName = Kind == PgcTabKind.Bangumi ? "bangumi" : "pgc";
            FeedGrid.Load(CreatePager, MediaCardShape.Horizontal);
        }
    }

    private HomeGridPager CreatePager()
    {
        string? cursor = null;
        return async cancellationToken =>
        {
            var first = cursor is null;
            var page = await App.Bili.Pgc.GetTabAsync(Kind, cursor, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            cursor = page.NextCursor;
            if (first)
            {
                ShowSections(page.Modules);
            }
            var feed = page.Modules.FirstOrDefault(module => module.Style == PgcModuleStyle.Feed);
            var items = (feed?.Items ?? [])
                .Select(object (card) => HomeCards.Season(card, MediaCardShape.Horizontal))
                .ToList();
            return new HomeGridPage(items, !page.HasNext || string.IsNullOrEmpty(page.NextCursor));
        };
    }

    private void ShowSections(IReadOnlyList<PgcModule> modules)
    {
        Sections.Children.Clear();
        _sections.Clear();
        foreach (var module in modules)
        {
            if (module.Style == PgcModuleStyle.Feed || module.Items.Count == 0)
            {
                continue;
            }
            var shape = module.Style == PgcModuleStyle.VerticalCard ? MediaCardShape.Vertical : MediaCardShape.Horizontal;
            var layout = new BiliGridLayout { ColumnSpacing = 20, RowSpacing = 0 };
            var repeater = new ItemsRepeater { Layout = layout, ItemTemplate = new HomeCardFactory { SkeletonShape = shape } };
            var section = new Section(
                module.Items.Select(card => (object)HomeCards.Season(card, shape)).ToList(),
                shape,
                layout,
                repeater);
            _sections.Add(section);

            Sections.Children.Add(new StackPanel
            {
                Margin = new Thickness(0, 0, 0, SectionSpacing),
                Children =
                {
                    new TextBlock { Text = module.Title, Style = (Style)Resources["SectionTitleStyle"] },
                    repeater,
                },
            });
        }

        var feed = modules.FirstOrDefault(module => module.Style == PgcModuleStyle.Feed);
        FeedTitle.Text = feed?.Title ?? string.Empty;
        FeedTitle.Visibility = FeedTitle.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateSections();
    }

    // Each section shows a single row: 5 / 4 horizontal cards or 7 / 6 posters depending on the window width.
    private void UpdateSections()
    {
        if (XamlRoot is null)
        {
            return;
        }
        var width = XamlRoot.Size.Width;
        foreach (var section in _sections)
        {
            var columns = section.Shape == MediaCardShape.Vertical ? Breakpoints.PosterGrid(width) : Breakpoints.VideoGrid(width);
            if (section.Layout.Columns == columns && section.Repeater.ItemsSource is not null)
            {
                continue;
            }
            section.Layout.Columns = columns;
            section.Repeater.ItemsSource = section.Items.Take(columns).ToList();
        }
    }

    private sealed record Section(IReadOnlyList<object> Items, MediaCardShape Shape, BiliGridLayout Layout, ItemsRepeater Repeater);
}
