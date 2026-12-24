namespace AirpodController.Engine.Transport;

/// <param name="Device">The AirPods this is about.</param>
/// <param name="Present">True when they arrived, false when they were removed.</param>
public readonly record struct DeviceChange(PodDevice Device, bool Present);

/// <summary>Reports AirPods arriving and leaving, without polling.</summary>
public interface IDeviceWatcher : IDisposable
{
    /// <summary>
    /// Raised in order, one at a time, on a background thread. Each device alternates between arrived and removed.
    /// Subscribe before <see cref="Start"/>. One call may still be running when Dispose returns.
    /// </summary>
    event Action<DeviceChange>? Changed;

    /// <summary>Reports devices already present as arrivals, then every change. False if Windows refused.</summary>
    bool Start();

    /// <summary>
    /// Asks Windows again what is present and reports the differences as changes, for use after sleep, when
    /// notifications can be missed. Completes after the last of them has been raised. Never throws.
    /// </summary>
    Task RefreshAsync();
}
