namespace AirpodController.Engine.Transport;

/// <summary>What Windows knows about the driver's device interfaces. Paths contain the address: never log them.</summary>
internal interface IDeviceInterfaces
{
    /// <summary>The interfaces present now; empty if there are none or the query failed.</summary>
    IReadOnlyList<string> ListPresent();

    Guid? FindContainerId(string path);

    /// <summary>
    /// Reports each arrival (true) and removal (false), in order, on a system thread that must not be held up.
    /// Disposing waits for a report in progress, so never dispose from inside one. Null if registration failed.
    /// </summary>
    IDisposable? Subscribe(Action<string, bool> onChange);
}
