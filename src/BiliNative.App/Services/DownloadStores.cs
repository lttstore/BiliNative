using Microsoft.UI.Dispatching;

namespace BiliNative.App.Services;

/// <summary>Process-wide access point of the download store used by the pages.</summary>
public static class DownloadStores
{
    private static IDownloadStore? _current;

    /// <summary>Store backed by <see cref="App.Downloads"/>; created on first use from the UI thread, whose dispatcher it posts to.</summary>
    public static LiveDownloadStore Live => field ??= new LiveDownloadStore(App.Downloads, DispatcherQueue.GetForCurrentThread());

    public static IDownloadStore Current
    {
        get => _current ?? Live;
        set => _current = value;
    }
}
