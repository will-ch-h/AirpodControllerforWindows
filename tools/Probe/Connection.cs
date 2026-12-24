using AirpodController.Engine.Transport;
using AirpodController.Protocol;

namespace AirpodController.Probe;

/// <summary>One connection, from finding the AirPods to letting go of them. Never reconnects.</summary>
/// <remarks>
/// Ported from main.cpp:486-489 and 670-690: handshake, features, subscribe, and subscribe again if no battery
/// message arrives within 2 seconds. Task A4 writes the real session.
/// </remarks>
internal sealed class Connection(Output output, byte[]? command)
{
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan BatteryTimeout = TimeSpan.FromSeconds(2);

    // Decoding our own command gives the message the AirPods send back when they accept it.
    private readonly IPodMessage? _expected = command is null ? null : Messages.Decode(command);
    private readonly TaskCompletionSource _handshake = NewSignal();
    private readonly TaskCompletionSource _features = NewSignal();
    private readonly TaskCompletionSource _battery = NewSignal();
    private readonly TaskCompletionSource _echo = NewSignal();
    private volatile bool _commandSent;

    /// <summary>True if everything asked for happened. Throws only for cancellation.</summary>
    public async Task<bool> RunAsync(CancellationToken ct)
    {
        TaskCompletionSource<PodDevice> found = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // Not disposed: a late removal report may still cancel it after this method returns.
        CancellationTokenSource lost = new();
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(ct, lost.Token);
        using IDeviceWatcher watcher = DriverTransport.CreateWatcher(output);
        watcher.Changed += change =>
        {
            if (change.Present)
            {
                found.TrySetResult(change.Device);
            }
            else if (found.Task.IsCompletedSuccessfully && found.Task.Result.Equals(change.Device))
            {
                lost.Cancel();
            }
        };

        try
        {
            output.Line("Looking for connected AirPods");
            if (!watcher.Start())
            {
                return false;
            }

            PodDevice device = await found.Task.WaitAsync(stop.Token);
            OpenResult open = await DriverTransport.CreateOpener(TimeProvider.System, output)
                .OpenAsync(device, stop.Token);
            if (open.Channel is not { } channel)
            {
                output.Line($"Could not open the channel: {open.Status}");
                return false;
            }

            output.Line("Channel open");
            Task listening = ListenAsync(channel, lost);
            try
            {
                return await TalkAsync(channel, stop.Token);
            }
            finally
            {
                await channel.DisposeAsync();
                await listening;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            output.Line("The AirPods disconnected");
            return false;
        }
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task<bool> ArrivesAsync(TaskCompletionSource signal, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            await signal.Task.WaitAsync(timeout, ct);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    private async Task ListenAsync(IDriverChannel channel, CancellationTokenSource lost)
    {
        try
        {
            await channel.ReceiveAsync(Handle, CancellationToken.None);
        }
        finally
        {
            await lost.CancelAsync();
        }
    }

    // The bytes are erased when this returns, so only the decoded message is used.
    private void Handle(ReadOnlySpan<byte> bytes)
    {
        IPodMessage message = Messages.Decode(bytes);
        using IDisposable? secret = message as IDisposable;
        output.Message(message);
        switch (message)
        {
            case HandshakeReply:
                _handshake.TrySetResult();
                break;
            case FeaturesReply:
                _features.TrySetResult();
                break;
            case BatteryMessage:
                _battery.TrySetResult();
                break;
        }

        if (_commandSent && message.Equals(_expected))
        {
            _echo.TrySetResult();
        }
    }

    private async Task<bool> TalkAsync(IDriverChannel channel, CancellationToken ct)
    {
        if (!await SendAsync(channel, "handshake", Commands.Handshake.ToArray(), ct)
            || !await RepliedAsync(_handshake, ct)
            || !await SendAsync(channel, "features", Commands.SetFeatures.ToArray(), ct)
            || !await RepliedAsync(_features, ct)
            || !await SendAsync(channel, "subscribe", Commands.Subscribe.ToArray(), ct))
        {
            return false;
        }

        if (!await ArrivesAsync(_battery, BatteryTimeout, ct)
            && !await SendAsync(channel, "subscribe again, no battery yet", Commands.Subscribe.ToArray(), ct))
        {
            return false;
        }

        if (command is null)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        }

        // Set first, because the answer can arrive before the write returns.
        _commandSent = true;
        if (!await SendAsync(channel, "setting", command!, ct))
        {
            return false;
        }

        bool confirmed = await ArrivesAsync(_echo, ReplyTimeout, ct);
        output.Line(confirmed ? "Confirmed by the AirPods" : "Sent, but the AirPods did not confirm it");
        return confirmed;
    }

    private async Task<bool> RepliedAsync(TaskCompletionSource reply, CancellationToken ct)
    {
        bool replied = await ArrivesAsync(reply, ReplyTimeout, ct);
        if (!replied)
        {
            output.Line("The AirPods did not reply");
        }

        return replied;
    }

    private async Task<bool> SendAsync(IDriverChannel channel, string what, byte[] message, CancellationToken ct)
    {
        output.Line($"Sending {what}");
        WriteResult result = await channel.WriteAsync(message, ct);
        if (result != WriteResult.Sent)
        {
            // If the link dropped or the user stopped, report that instead.
            ct.ThrowIfCancellationRequested();
            output.Line($"Sending failed: {result}");
        }

        return result == WriteResult.Sent;
    }
}
