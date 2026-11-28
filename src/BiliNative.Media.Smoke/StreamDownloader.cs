using System.Diagnostics;
using System.Net;
using BiliNative.Network;

namespace BiliNative.Media.Smoke;

/// <summary>Downloads a DASH stream with ranged GETs, trying the base URL first and then the backups.</summary>
internal sealed class StreamDownloader(BiliClient client)
{
    private const long RangeSize = 8 * 1024 * 1024;

    public async Task DownloadAsync(IEnumerable<string> urls, string path, CancellationToken cancellationToken)
    {
        if (File.Exists(path) && new FileInfo(path).Length > 0)
        {
            Console.WriteLine($"  reuse {Path.GetFileName(path)} ({new FileInfo(path).Length / 1024.0 / 1024:F1} MiB)");
            return;
        }

        Exception? last = null;
        foreach (var url in urls)
        {
            try
            {
                var watch = Stopwatch.StartNew();
                var length = await DownloadFromAsync(url, path + ".part", cancellationToken);
                File.Move(path + ".part", path, overwrite: true);
                Console.WriteLine($"  downloaded {Path.GetFileName(path)}: {length / 1024.0 / 1024:F1} MiB in {watch.Elapsed.TotalSeconds:F1} s");
                return;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                last = ex;
                Console.WriteLine($"  host {new Uri(url).Host} failed: {ex.Message}");
            }
        }

        throw new IOException($"Every URL failed for {Path.GetFileName(path)}.", last);
    }

    public async Task<byte[]> GetBytesAsync(string url, CancellationToken cancellationToken)
    {
        using var request = CreateRequest(url, null);
        using var response = await client.Http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync(cancellationToken);
    }

    private async Task<long> DownloadFromAsync(string url, string path, CancellationToken cancellationToken)
    {
        await using var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024, useAsync: true);
        long position = 0;
        long? total = null;
        while (total is null || position < total)
        {
            var end = position + RangeSize - 1;
            if (total is { } t)
            {
                end = Math.Min(end, t - 1);
            }

            using var request = CreateRequest(url, (position, end));
            using var response = await client.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode != HttpStatusCode.PartialContent)
            {
                throw new HttpRequestException($"HTTP {(int)response.StatusCode} for a ranged request.");
            }

            var contentRange = response.Content.Headers.ContentRange;
            total ??= contentRange?.Length ?? throw new HttpRequestException("No Content-Range length.");
            end = contentRange?.To ?? end;
            await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
            var before = output.Position;
            await body.CopyToAsync(output, cancellationToken);
            var received = output.Position - before;
            if (received != end - position + 1)
            {
                throw new IOException($"Range {position}-{end} returned {received} bytes.");
            }

            position = end + 1;
        }

        return position;
    }

    private HttpRequestMessage CreateRequest(string url, (long Start, long End)? range)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Referrer = new Uri("https://www.bilibili.com");
        request.Headers.Remove("User-Agent");
        request.Headers.TryAddWithoutValidation("User-Agent", client.Options.UserAgent);
        if (range is { } r)
        {
            request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(r.Start, r.End);
        }

        return request;
    }
}
