using AirpodController.Engine.Interop;

namespace AirpodController.Engine.Transport;

/// <summary>Whether the Bluetooth driver can be used. Declared from worst to best.</summary>
public enum DriverCondition
{
    /// <summary>Windows could not be asked.</summary>
    Unknown,

    NotInstalled,

    /// <summary>Installed, but Windows cannot start it, for example because Test Mode is off.</summary>
    NotWorking,

    Working,
}

/// <summary>The installed Bluetooth driver.</summary>
/// <param name="Condition">Whether the driver can be used.</param>
/// <param name="Version">Such as 19.57.43.736, or null if it is not known. Never known without paired AirPods.</param>
public readonly record struct DriverInfo(DriverCondition Condition, string? Version)
{
    /// <summary>Asks Windows, without opening the driver. Blocks, so do not call it on the UI thread. Never throws.</summary>
    public static DriverInfo Read()
    {
        try
        {
            return DriverStatus.ReadInfo();
        }
        catch (Exception)
        {
            return default;
        }
    }
}
