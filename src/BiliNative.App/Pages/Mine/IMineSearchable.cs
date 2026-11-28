namespace BiliNative.App.Pages.Mine;

/// <summary>A tab of the 我的 page that filters its list with the page's search box.</summary>
public interface IMineSearchable
{
    /// <summary>Filters the list by <paramref name="query"/>; an empty query shows the whole list.</summary>
    void Search(string query);
}
