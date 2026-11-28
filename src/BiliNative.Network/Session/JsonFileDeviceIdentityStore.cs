using System.Text.Json;
using BiliNative.Network.Internal.Json;

namespace BiliNative.Network.Session;

/// <summary>
/// Stores the device identity as JSON, by default at <c>%LOCALAPPDATA%\BiliNative\device.json</c>.
/// Writes are atomic (temp file + replace) so a crash never leaves a truncated file behind.
/// </summary>
public sealed class JsonFileDeviceIdentityStore : IDeviceIdentityStore
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public JsonFileDeviceIdentityStore(string? filePath = null)
    {
        FilePath = filePath ?? DefaultFilePath;
    }

    /// <summary><c>%LOCALAPPDATA%\BiliNative\device.json</c>.</summary>
    public static string DefaultFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "BiliNative",
        "device.json");

    public string FilePath { get; }

    public async ValueTask<DeviceIdentity?> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(FilePath))
            {
                return null;
            }

            await using var stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
            return await JsonSerializer.DeserializeAsync(stream, DeviceIdentityJsonContext.Default.DeviceIdentity, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // A corrupt or unreadable file is treated as "no identity"; a new one will be created and saved.
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask SaveAsync(DeviceIdentity identity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(identity);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var directory = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var tempPath = FilePath + ".tmp";
            await using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                await JsonSerializer.SerializeAsync(stream, identity, DeviceIdentityJsonContext.Default.DeviceIdentity, cancellationToken)
                    .ConfigureAwait(false);
            }

            File.Move(tempPath, FilePath, overwrite: true);
        }
        finally
        {
            _gate.Release();
        }
    }
}
