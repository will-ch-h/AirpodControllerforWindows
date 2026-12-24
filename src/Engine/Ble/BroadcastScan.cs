using System.Runtime.InteropServices.WindowsRuntime;
using AirpodController.Contracts;
using AirpodController.Engine.Keys;
using AirpodController.Protocol;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;

namespace AirpodController.Engine.Ble;

/// <summary>A broadcast from one of the user's own sets.</summary>
internal readonly record struct Broadcast(string SetId, ProximityMessage Message, BleBattery Battery)
{
    public override string ToString() => $"{nameof(Broadcast)} {{ [redacted] }}";
}

/// <summary>Listens for broadcasts from known AirPods until disposed. Only listens; never sends anything.</summary>
/// <remarks>Replaces the scanning in ble/blemanager.cpp:77-118.</remarks>
internal sealed class BroadcastScan : IDisposable
{
    private const string Area = "ble";

    // A field in an advertisement holds at most 255 bytes, one of them its type.
    private const uint MaxDataLength = 254;
    private const ushort AppleCompanyId = 0x004C;
    private const byte ManufacturerData = 0xFF;

    private readonly Lock _gate = new();
    private readonly BluetoothLEAdvertisementWatcher _watcher = new();
    private readonly BroadcastCipher[] _ciphers;
    private readonly Action<Broadcast> _onBroadcast;
    private readonly Action _onFailed;
    private readonly Log _log;
    private bool _disposed;

    private BroadcastScan(BroadcastCipher[] ciphers, Action<Broadcast> onBroadcast, Action onFailed, Log log)
    {
        _ciphers = ciphers;
        _onBroadcast = onBroadcast;
        _onFailed = onFailed;
        _log = log;

        // Apple's company id, lowest byte first, then the proximity type. Windows drops everything else.
        _watcher.AdvertisementFilter.BytePatterns.Add(
            new BluetoothLEAdvertisementBytePattern(ManufacturerData, 0, new byte[] { 0x4C, 0x00, 0x07 }.AsBuffer()));
        _watcher.Received += OnReceived;
        _watcher.Stopped += OnStopped;
    }

    /// <summary>True if AirPods were heard that no key fits: strangers', or ours with keys that are out of date.</summary>
    public bool HeardUnknown { get; private set; }

    /// <summary>Both callbacks run on a system thread. Null if Windows cannot listen, for example with no radio.</summary>
    public static BroadcastScan? TryStart(
        IEnumerable<PodKeys> keys, Action<Broadcast> onBroadcast, Action onFailed, Log log)
    {
        BroadcastCipher[] ciphers = [.. keys.Select(k => new BroadcastCipher(k))];
        BroadcastScan? scan = null;
        try
        {
            scan = new BroadcastScan(ciphers, onBroadcast, onFailed, log);
            scan._watcher.Start();
            return scan;
        }
        catch (Exception e)
        {
            // Windows reports a missing or disabled radio with many different errors.
            log.Write(LogLevel.Info, Area, "Cannot listen for broadcasts", e);
            scan?.Dispose();
            Array.ForEach(ciphers, c => c.Dispose());
            return null;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Array.ForEach(_ciphers, c => c.Dispose());
        }

        // Outside the lock, in case Windows waits for a callback that wants it.
        try
        {
            _watcher.Received -= OnReceived;
            _watcher.Stopped -= OnStopped;
            _watcher.Stop();
        }
        catch (Exception e)
        {
            _log.Write(LogLevel.Info, Area, "Stopping failed", e);
        }
    }

    // Anyone nearby can send these. Nothing about the sender or content is logged.
    private void OnReceived(
        BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
    {
        try
        {
            foreach (BluetoothLEManufacturerData field in args.Advertisement.GetManufacturerDataByCompanyId(AppleCompanyId))
            {
                if (field.Data is { } data && data.Length is >= ProximityMessage.MinLength and <= MaxDataLength)
                {
                    Handle(args.BluetoothAddress, data.ToArray());
                }
            }
        }
        catch (Exception e)
        {
            // An exception must not cross into Windows.
            _log.Write(LogLevel.Debug, Area, "A broadcast could not be read", e);
        }
    }

    private void Handle(ulong address, ReadOnlySpan<byte> data)
    {
        if (!ProximityMessage.TryParse(data, out ProximityMessage message, out ReadOnlySpan<byte> payload))
        {
            return;
        }

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            foreach (BroadcastCipher cipher in _ciphers)
            {
                if (cipher.Resolves(address) && cipher.TryDecrypt(payload, out BleBattery battery))
                {
                    _onBroadcast(new Broadcast(cipher.SetId, message, battery));
                    return;
                }
            }

            HeardUnknown = true;
        }
    }

    private void OnStopped(
        BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementWatcherStoppedEventArgs args)
    {
        if (args.Error != BluetoothError.Success)
        {
            _onFailed();
        }
    }
}
