namespace AirpodController.Engine.Transport;

/// <summary>Receives one whole message. The bytes are erased when this returns, so decode them, never keep them.</summary>
public delegate void MessageHandler(ReadOnlySpan<byte> message);

public enum ChannelEnd
{
    /// <summary>We disposed the channel.</summary>
    Closed,

    /// <summary>The AirPods or the driver went away.</summary>
    DeviceGone,

    /// <summary>The driver returned something impossible, or a message too big for the buffer.</summary>
    Fault,
}

public enum WriteResult
{
    Sent,

    /// <summary>The driver did not finish in time. The message may still have been sent, so drop the channel.</summary>
    TimedOut,

    /// <summary>The channel is closed or the device is gone.</summary>
    Failed,
}

/// <summary>An open connection to one set of AirPods.</summary>
public interface IDriverChannel : IAsyncDisposable
{
    /// <summary>
    /// Reads until the channel ends, calling <paramref name="onMessage"/> for each message, in order and one at a
    /// time, on a background thread. Call it once per channel. Throws only for cancellation, misuse, or if
    /// <paramref name="onMessage"/> throws.
    /// </summary>
    Task<ChannelEnd> ReceiveAsync(MessageHandler onMessage, CancellationToken ct);

    /// <summary>
    /// Sends one message; concurrent calls queue. Throws only for cancellation, after which the message may still
    /// have been sent, or misuse.
    /// </summary>
    Task<WriteResult> WriteAsync(ReadOnlyMemory<byte> message, CancellationToken ct);
}
