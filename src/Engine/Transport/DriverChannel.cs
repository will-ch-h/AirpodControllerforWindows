using System.Security.Cryptography;
using AirpodController.Contracts;

namespace AirpodController.Engine.Transport;

/// <summary>Reads and writes whole messages, and never reuses a buffer the driver may still hold.</summary>
/// <remarks>
/// Ported from winl2capsocket.cpp:165-235. The old app returned from a write after 2 seconds while the driver could
/// still use the buffer. Here a caller can stop waiting at any time, but the buffer belongs to the operation until
/// the driver reports it complete. At most one read and one write are ever with the driver.
/// </remarks>
internal sealed class DriverChannel(IDeviceFile file, TimeProvider clock, Log log, Action? onClosed = null)
    : IDriverChannel
{
    /// <summary>The driver's own limit. Each read returns one message.</summary>
    internal const int BufferSize = 1024;

    /// <summary>Stops a driver that keeps returning nothing from spinning the read loop.</summary>
    internal const int MaxEmptyReads = 64;

    internal static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(2);
    internal static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(2);

    private const string Area = "channel";

    // Neither is disposed: both can still be in use after DisposeAsync, and neither holds a native resource.
    private readonly CancellationTokenSource _closing = new();
    private readonly SemaphoreSlim _writeSlot = new(1, 1);

    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _receiving;
    private int _disposed;

    public Task<ChannelEnd> ReceiveAsync(MessageHandler onMessage, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(onMessage);
        if (Interlocked.Exchange(ref _receiving, 1) != 0)
        {
            throw new InvalidOperationException("A channel can be received from only once.");
        }

        // Off the caller's thread, because reads that complete at once would otherwise run the handler on it.
        return Task.Run(() => ReceiveLoopAsync(onMessage, ct), ct);
    }

    public async Task<WriteResult> WriteAsync(ReadOnlyMemory<byte> message, CancellationToken ct)
    {
        if (message.IsEmpty || message.Length > BufferSize)
        {
            throw new ArgumentException("A message must be 1 to 1024 bytes.", nameof(message));
        }

        using CancellationTokenSource timeout = new(WriteTimeout, clock);
        using CancellationTokenSource stop =
            CancellationTokenSource.CreateLinkedTokenSource(ct, _closing.Token, timeout.Token);
        IPendingIo? write = null;
        try
        {
            // Held until the driver has finished with the previous message, even if its caller gave up.
            await _writeSlot.WaitAsync(stop.Token).ConfigureAwait(false);

            byte[] buffer = GC.AllocateUninitializedArray<byte>(message.Length, pinned: true);
            message.CopyTo(buffer);
            write = file.Write(buffer);
            _ = FinishWriteAsync(write, buffer);

            IoResult result = await write.Completion.WaitAsync(stop.Token).ConfigureAwait(false);
            if (result.Error == Win32Error.Success && result.Bytes == message.Length)
            {
                return WriteResult.Sent;
            }

            log.Write(LogLevel.Info, Area, $"Write failed, error {result.Error}");
            return WriteResult.Failed;
        }
        catch (OperationCanceledException)
        {
            write?.Cancel();
            ct.ThrowIfCancellationRequested();
            if (_closing.IsCancellationRequested)
            {
                return WriteResult.Failed;
            }

            log.Write(LogLevel.Warning, Area, "Write timed out");
            return WriteResult.TimedOut;
        }
    }

    /// <summary>
    /// Ends the receive and any write at once, and closes the handle on its own thread. Waits for the close so that
    /// the device can be reopened, but not forever.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _closing.Cancel();
            DedicatedThread.Start("AirPods close", CloseFile);
        }

        try
        {
            await _closed.Task.WaitAsync(CloseTimeout, clock).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            log.Write(LogLevel.Warning, Area, "The driver is slow to close; not waiting");
        }
    }

    private static async Task EraseWhenDoneAsync(IPendingIo io, byte[] buffer)
    {
        await io.Completion.ConfigureAwait(false);
        CryptographicOperations.ZeroMemory(buffer);
    }

    private async Task FinishWriteAsync(IPendingIo write, byte[] buffer)
    {
        await EraseWhenDoneAsync(write, buffer).ConfigureAwait(false);
        _writeSlot.Release();
    }

    private async Task<ChannelEnd> ReceiveLoopAsync(MessageHandler onMessage, CancellationToken ct)
    {
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(ct, _closing.Token);
        byte[] buffer = GC.AllocateArray<byte>(BufferSize, pinned: true);
        int emptyReads = 0;
        while (!stop.IsCancellationRequested)
        {
            IPendingIo read = file.Read(buffer);
            IoResult result;
            try
            {
                result = await read.Completion.WaitAsync(stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // The driver may still write to the buffer, so it is erased only once the read really ends.
                read.Cancel();
                _ = EraseWhenDoneAsync(read, buffer);
                break;
            }

            try
            {
                if (stop.IsCancellationRequested)
                {
                    break;
                }

                if (EndFor(result) is { } end)
                {
                    log.Write(LogLevel.Info, Area, $"Receive ended: {end}, error {result.Error}");
                    return end;
                }

                if (result.Bytes > 0)
                {
                    emptyReads = 0;
                    onMessage(buffer.AsSpan(0, (int)result.Bytes));
                }
                else if (++emptyReads == MaxEmptyReads)
                {
                    log.Write(LogLevel.Warning, Area, "Receive ended: too many empty reads");
                    return ChannelEnd.Fault;
                }
            }
            finally
            {
                // The whole buffer, in case the driver wrote more than it said. It can hold Bluetooth keys.
                CryptographicOperations.ZeroMemory(buffer);
            }
        }

        ct.ThrowIfCancellationRequested();
        return ChannelEnd.Closed;
    }

    private static ChannelEnd? EndFor(IoResult result) => result.Error switch
    {
        Win32Error.Success => result.Bytes <= BufferSize ? null : ChannelEnd.Fault,

        // The rest of the message would arrive as if it were a new one, so stop instead of misreading it.
        Win32Error.MoreData or Win32Error.InsufficientBuffer => ChannelEnd.Fault,
        _ => ChannelEnd.DeviceGone,
    };

    private void CloseFile()
    {
        file.Close();
        onClosed?.Invoke();
        _closed.TrySetResult();
    }
}
