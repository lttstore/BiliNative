using System.Threading.Channels;

namespace BiliNative.App.Services;

/// <summary>
/// Small append-only diagnostics log (%LOCALAPPDATA%\BiliNative\logs\app.log), written on a background
/// task so callers on the UI or mpv threads never block on disk I/O.
/// </summary>
internal static class AppLog
{
    private const long MaxBytes = 2 * 1024 * 1024;

    private static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BiliNative", "logs", "app.log");

    private static readonly Channel<string> Lines = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });

    static AppLog()
    {
        _ = Task.Run(WriteLoopAsync);
    }

    public static void Write(string category, string message)
        => Lines.Writer.TryWrite($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{category}] {message}");

    private static async Task WriteLoopAsync()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
        if (File.Exists(LogPath) && new FileInfo(LogPath).Length > MaxBytes)
        {
            File.Move(LogPath, LogPath + ".old", overwrite: true);
        }
        await foreach (var line in Lines.Reader.ReadAllAsync())
        {
            try
            {
                await File.AppendAllTextAsync(LogPath, line + Environment.NewLine);
            }
            catch (IOException)
            {
            }
        }
    }
}
