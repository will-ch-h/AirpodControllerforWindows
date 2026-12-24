using System.Threading.Channels;
using AirpodController.Contracts;

namespace AirpodController.Engine.Transport;

/// <summary>Turns Windows' device notifications into an ordered, duplicate-free stream of changes.</summary>
/// <remarks>
/// Replaces the 2 second timer in main.cpp:522-541. Subscribes before listing, so a device that arrives in between is
/// not missed; it may be seen twice, and the second time is ignored. Reports are queued because the system thread
/// must not be held up, and because unsubscribing from inside a report would deadlock.
/// </remarks>
internal sealed class DeviceWatcher(IDeviceInterfaces interfaces, Log log) : IDeviceWatcher
{
    private const string Area = "watcher";

    private readonly DeviceLocator _locator = new(interfaces);
    private readonly Channel<Report> _reports =
        Channel.CreateUnbounded<Report>(new UnboundedChannelOptions { SingleReader = true });

    private readonly Lock _gate = new();
    private IDisposable? _subscription;
    private bool _started;
    private volatile bool _disposed;

    public event Action<DeviceChange>? Changed;

    public bool Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started)
            {
                throw new InvalidOperationException("The watcher is already started.");
            }

            _subscription = interfaces.Subscribe((path, present) => _reports.Writer.TryWrite(new Report(path, present)));
            if (_subscription is null)
            {
                log.Write(LogLevel.Error, Area, "Windows refused device notifications");
                return false;
            }

            _started = true;
        }

        _ = Task.Run(PumpAsync);
        return true;
    }

    public Task RefreshAsync()
    {
        lock (_gate)
        {
            // Queued behind earlier reports, so the answer is compared with everything already known.
            TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return _started && _reports.Writer.TryWrite(new Report(Refreshed: done)) ? done.Task : Task.CompletedTask;
        }
    }

    public void Dispose()
    {
        IDisposable? subscription;
        lock (_gate)
        {
            _disposed = true;
            subscription = _subscription;
            _subscription = null;
        }

        subscription?.Dispose();
        _reports.Writer.TryComplete();
    }

    private async Task PumpAsync()
    {
        Dictionary<string, PodDevice> present = new(StringComparer.OrdinalIgnoreCase);
        Compare(present);
        await foreach (Report report in _reports.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            if (report.Refreshed is { } done)
            {
                Compare(present);
                done.TrySetResult();
            }
            else
            {
                Apply(present, report.Path, report.Present);
            }
        }
    }

    // Reports what is new or gone. If Windows cannot say, what is known stays.
    private void Compare(Dictionary<string, PodDevice> present)
    {
        if (_disposed || _locator.ListPresent() is not { } listed)
        {
            return;
        }

        HashSet<string> now = new(listed, StringComparer.OrdinalIgnoreCase);
        foreach (string path in present.Keys.Where(p => !now.Contains(p)).ToList())
        {
            Apply(present, path, arrived: false);
        }

        foreach (string path in listed)
        {
            Apply(present, path, arrived: true);
        }
    }

    private void Apply(Dictionary<string, PodDevice> present, string path, bool arrived)
    {
        if (_disposed || !DeviceLocator.IsPodPath(path))
        {
            return;
        }

        PodDevice? device;
        if (arrived)
        {
            if (present.ContainsKey(path))
            {
                return;
            }

            device = _locator.Describe(path);
            present.Add(path, device);
        }
        else if (!present.Remove(path, out device))
        {
            return;
        }

        log.Write(LogLevel.Info, Area, arrived ? "Device arrived" : "Device removed");
        try
        {
            Changed?.Invoke(new DeviceChange(device, arrived));
        }
        catch (Exception e)
        {
            // One faulty handler must not stop all later arrivals from being seen.
            log.Write(LogLevel.Error, Area, "A device handler failed", e);
        }
    }

    /// <summary>A change to one path, or a request to compare everything if <paramref name="Refreshed"/> is set.</summary>
    private readonly record struct Report(string Path = "", bool Present = false, TaskCompletionSource? Refreshed = null);
}
