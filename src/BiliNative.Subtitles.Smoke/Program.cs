using System.Globalization;
using System.Text;
using BiliNative.Subtitles.Smoke;

// Subtitle pipeline smoke test. Offline checks run against in-process fake services and a synthetic DASH stream;
// --live additionally cuts one clip from a real Bilibili audio stream (anonymous, read-only) and remuxes it locally.
// No audio is ever sent to a recognition or translation service.
// Usage: BiliNative.Subtitles.Smoke [--live] [--bvid <BV id>]

Console.OutputEncoding = Encoding.UTF8;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

var live = args.Contains("--live");
var bvid = "BV1rp4y1e745";
for (var i = 0; i < args.Length - 1; i++)
{
    if (args[i] == "--bvid")
    {
        bvid = args[i + 1];
    }
}

var work = Path.Combine(Path.GetTempPath(), "BiliNative.Subtitles.Smoke", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(work);
var failures = 0;
try
{
    failures += await OfflineChecks.RunAsync(work);
    if (live)
    {
        failures += await LiveCheck.RunAsync(bvid, work);
    }
}
finally
{
    try
    {
        Directory.Delete(work, recursive: true);
    }
    catch (IOException)
    {
    }
}

Console.WriteLine();
Console.WriteLine(failures == 0 ? "ALL CHECKS PASSED" : $"{failures} CHECK(S) FAILED");
return failures == 0 ? 0 : 1;
