using System.Globalization;
using AirpodController.Contracts;
using Windows.Devices.Bluetooth;

namespace AirpodController.Engine.Transport;

/// <summary>Asks Windows about the Bluetooth connection. Never connects, and never logs the address.</summary>
internal sealed class PodConnections(Log log) : IPodConnections
{
    private const string Area = "connection";

    private readonly Lock _gate = new();

    /// <summary>The value is null until Windows has found the device.</summary>
    private readonly Dictionary<PodDevice, BluetoothDevice?> _followed = [];
    private bool _disposed;

    public event Action<PodDevice>? Changed;

    public void Follow(PodDevice device)
    {
        lock (_gate)
        {
            if (_disposed || !_followed.TryAdd(device, null))
            {
                return;
            }
        }

        _ = FindAsync(device);
    }

    public void Unfollow(PodDevice device)
    {
        BluetoothDevice? found;
        lock (_gate)
        {
            _followed.Remove(device, out found);
        }

        found?.Dispose();
    }

    public bool IsConnected(PodDevice device)
    {
        lock (_gate)
        {
            try
            {
                return _followed.GetValueOrDefault(device)?.ConnectionStatus == BluetoothConnectionStatus.Connected;
            }
            catch (Exception e)
            {
                // Windows reports a radio that went away with many different errors.
                log.Write(LogLevel.Info, Area, "Windows could not say whether it is connected", e);
                return false;
            }
        }
    }

    public void Dispose()
    {
        List<BluetoothDevice?> found;
        lock (_gate)
        {
            _disposed = true;
            found = [.. _followed.Values];
            _followed.Clear();
        }

        found.ForEach(d => d?.Dispose());
    }

    private async Task FindAsync(PodDevice device)
    {
        try
        {
            if (!ulong.TryParse(
                DeviceLocator.AddressIn(device.Path), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong address)
                || await BluetoothDevice.FromBluetoothAddressAsync(address) is not { } found)
            {
                log.Write(LogLevel.Info, Area, "Windows does not know this device");
                return;
            }

            bool kept;
            lock (_gate)
            {
                // It may have been removed, or removed and added again, in the meantime.
                kept = _followed.TryGetValue(device, out BluetoothDevice? current) && current is null;
                if (kept)
                {
                    _followed[device] = found;
                    found.ConnectionStatusChanged += (_, _) => Changed?.Invoke(device);
                }
            }

            if (kept)
            {
                Changed?.Invoke(device);
            }
            else
            {
                found.Dispose();
            }
        }
        catch (Exception e)
        {
            log.Write(LogLevel.Info, Area, "Windows could not find the device", e);
        }
    }
}
