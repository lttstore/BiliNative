using System.Runtime.InteropServices;
using System.Text.Json;

namespace BiliNative.Subtitles.Security;

/// <summary>
/// API keys by name, stored in one file encrypted with DPAPI for the current Windows user (the same protection as the
/// login session), so that they never appear in plain text on disk. Thread-safe.
/// </summary>
public sealed partial class CredentialStore
{
    private readonly Lock _lock = new();
    private readonly string _path;
    private Dictionary<string, string>? _values;

    public CredentialStore(string path)
    {
        _path = path;
    }

    /// <summary>Raised after a value is set or removed; never carries the value.</summary>
    public event Action<string>? Changed;

    public string? Get(string name)
    {
        lock (_lock)
        {
            return Load().TryGetValue(name, out var value) ? value : null;
        }
    }

    public bool Has(string name) => !string.IsNullOrEmpty(Get(name));

    /// <summary>Stores <paramref name="value"/>; null or blank removes the entry. Returns false when the file could not be written.</summary>
    public bool Set(string name, string? value)
    {
        bool saved;
        lock (_lock)
        {
            var values = Load();
            var trimmed = value?.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                if (!values.Remove(name))
                {
                    return true;
                }
            }
            else
            {
                if (values.TryGetValue(name, out var current) && current == trimmed)
                {
                    return true;
                }

                values[name] = trimmed;
            }

            saved = Save(values);
        }

        Changed?.Invoke(name);
        return saved;
    }

    private Dictionary<string, string> Load()
    {
        if (_values is not null)
        {
            return _values;
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            if (File.Exists(_path))
            {
                var json = Unprotect(File.ReadAllBytes(_path));
                using var document = JsonDocument.Parse(json);
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.String)
                    {
                        values[property.Name] = property.Value.GetString()!;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            // An unreadable file (another user's, or damaged) is treated as empty; the keys have to be entered again.
        }

        _values = values;
        return values;
    }

    private bool Save(Dictionary<string, string> values)
    {
        try
        {
            using var buffer = new MemoryStream();
            using (var writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();
                foreach (var (name, value) in values)
                {
                    writer.WriteString(name, value);
                }

                writer.WriteEndObject();
            }

            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temporary = _path + ".tmp";
            File.WriteAllBytes(temporary, Protect(buffer.ToArray()));
            File.Move(temporary, _path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
    }

    internal static byte[] Protect(byte[] data) => Transform(data, encrypt: true);

    internal static byte[] Unprotect(byte[] data) => Transform(data, encrypt: false);

    private static unsafe byte[] Transform(byte[] data, bool encrypt)
    {
        fixed (byte* input = data)
        {
            var source = new DataBlob { Size = (uint)data.Length, Data = input };
            DataBlob result;
            var ok = encrypt
                ? CryptProtectData(&source, null, null, null, null, UiForbidden, &result)
                : CryptUnprotectData(&source, null, null, null, null, UiForbidden, &result);
            if (!ok)
            {
                throw new InvalidOperationException($"DPAPI failed: {Marshal.GetLastPInvokeError()}");
            }

            try
            {
                return new ReadOnlySpan<byte>(result.Data, (int)result.Size).ToArray();
            }
            finally
            {
                LocalFree((nint)result.Data);
            }
        }
    }

    /// <summary>CRYPTPROTECT_UI_FORBIDDEN: never prompt.</summary>
    private const uint UiForbidden = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct DataBlob
    {
        public uint Size;
        public byte* Data;
    }

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool CryptProtectData(
        DataBlob* dataIn, char* description, DataBlob* entropy, void* reserved, void* prompt, uint flags, DataBlob* dataOut);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool CryptUnprotectData(
        DataBlob* dataIn, char** description, DataBlob* entropy, void* reserved, void* prompt, uint flags, DataBlob* dataOut);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint handle);
}
