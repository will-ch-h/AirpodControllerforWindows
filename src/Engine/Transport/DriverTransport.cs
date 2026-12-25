using AirpodController.Contracts;
using AirpodController.Engine.Interop;

namespace AirpodController.Engine.Transport;

/// <summary>Creates the parts that talk to the real driver. Creating them does not touch it yet.</summary>
public static class DriverTransport
{
    public static IDeviceWatcher CreateWatcher(Log log) =>
        new DeviceWatcher(new DeviceInterfaces(DeviceInterfaces.PodChannel), log);

    public static IPodConnections CreateConnections(Log log) => new PodConnections(log);

    /// <summary>Use one opener for the whole process: it limits how many calls can be stuck in the driver.</summary>
    public static IChannelOpener CreateOpener(TimeProvider clock, Log log) =>
        new ChannelOpener(new DeviceFileOpener(), clock, log);
}
