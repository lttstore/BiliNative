namespace BiliNative.Network.Session;

/// <summary>Persists the anonymous device identity between launches.</summary>
public interface IDeviceIdentityStore
{
    /// <summary>Returns the stored identity, or null when none exists or it cannot be read.</summary>
    ValueTask<DeviceIdentity?> LoadAsync(CancellationToken cancellationToken = default);

    ValueTask SaveAsync(DeviceIdentity identity, CancellationToken cancellationToken = default);
}

/// <summary>Keeps the identity in memory only; a new device is created on every launch.</summary>
public sealed class InMemoryDeviceIdentityStore : IDeviceIdentityStore
{
    private DeviceIdentity? _identity;

    public ValueTask<DeviceIdentity?> LoadAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(_identity);

    public ValueTask SaveAsync(DeviceIdentity identity, CancellationToken cancellationToken = default)
    {
        _identity = identity;
        return ValueTask.CompletedTask;
    }
}
