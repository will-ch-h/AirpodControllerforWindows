using AirpodController.Contracts;

namespace AirpodController.Engine.Transport;

/// <summary>Opens the driver channel without ever waiting on a hung driver.</summary>
/// <remarks>
/// Ported from winl2capsocket.cpp:101-163, with a timeout added. Opening makes the driver look up the service and
/// connect, which can hang and cannot be cancelled. Each open therefore runs on its own thread, and a single
/// <see cref="TaskCompletionSource{T}"/> decides who won: if the caller has already given up, the thread closes the
/// handle itself.
/// </remarks>
internal sealed class ChannelOpener(IDeviceFileOpener files, TimeProvider clock, Log log) : IChannelOpener
{
    /// <summary>
    /// Handles being opened, in use or being closed. One is normal; the rest is room to recover from a stale device.
    /// </summary>
    internal const int MaxHandles = 4;

    /// <summary>Longer than Bluetooth's own page timeout of about 5 seconds.</summary>
    internal static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(10);

    private const string Area = "opener";

    private int _handles;

    public async Task<OpenResult> OpenAsync(PodDevice device, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(device);
        ct.ThrowIfCancellationRequested();
        if (Interlocked.Increment(ref _handles) > MaxHandles)
        {
            Release();
            log.Write(LogLevel.Error, Area, "Too many opens or closes are stuck in the driver");
            return new OpenResult(OpenStatus.Stuck, null);
        }

        TaskCompletionSource<OpenResult> outcome = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenSource timeout = new(OpenTimeout, clock);
        using CancellationTokenRegistration onTimeout =
            timeout.Token.Register(() => outcome.TrySetResult(new OpenResult(OpenStatus.TimedOut, null)));
        using CancellationTokenRegistration onCancel = ct.Register(() => outcome.TrySetCanceled(ct));

        DedicatedThread.Start("AirPods open", () => Open(device.Path, outcome));
        OpenResult result = await outcome.Task.ConfigureAwait(false);
        if (result.Status == OpenStatus.TimedOut)
        {
            log.Write(LogLevel.Warning, Area, "Open timed out");
        }

        return result;
    }

    private static OpenStatus StatusFor(uint error) => error switch
    {
        Win32Error.FileNotFound or Win32Error.PathNotFound or Win32Error.NoSuchDevice
            or Win32Error.DeviceNotConnected => OpenStatus.NotFound,
        Win32Error.AccessDenied or Win32Error.SharingViolation or Win32Error.Busy => OpenStatus.InUse,
        _ => OpenStatus.Failed,
    };

    private void Open(string path, TaskCompletionSource<OpenResult> outcome)
    {
        IDeviceFile? file = files.Open(path, out uint error);
        if (file is null)
        {
            Release();
            log.Write(LogLevel.Info, Area, $"Open failed, error {error}");
            outcome.TrySetResult(new OpenResult(StatusFor(error), null));
            return;
        }

        DriverChannel channel = new(file, clock, log, Release);
        if (!outcome.TrySetResult(new OpenResult(OpenStatus.Opened, channel)))
        {
            log.Write(LogLevel.Info, Area, "Closing a handle that opened too late");
            file.Close();
            Release();
        }
    }

    private void Release() => Interlocked.Decrement(ref _handles);
}
