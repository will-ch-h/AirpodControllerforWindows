namespace AirpodController.Engine.Transport;

internal interface IDriverStatus
{
    /// <summary>
    /// True if AirPods are paired but Windows has no working driver for their control channel. False if the driver
    /// works, nothing is paired, or it cannot tell. Read-only: opens no device.
    /// </summary>
    bool IsDriverMissing();
}
