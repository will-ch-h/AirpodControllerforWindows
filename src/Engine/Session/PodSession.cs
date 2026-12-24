using System.Threading.Channels;
using AirpodController.Contracts;
using AirpodController.Engine.Interop;
using AirpodController.Engine.Transport;
using AirpodController.Protocol;

namespace AirpodController.Engine.Session;

/// <summary>The real session, over the driver's control channel.</summary>
/// <remarks>
/// Ported from main.cpp:206-328, 486-541 and 595-783. One loop owns all state: device changes, messages, timers and
/// commands are queued to it, so nothing here needs a lock and events are raised in order. Work that waits runs
/// outside the loop and queues its result; anything from a connection that has since ended is ignored.
/// After a failure or a drop it tries again only while Windows lists the device; otherwise it waits for an arrival.
/// </remarks>
public sealed class PodSession : IPodSession
{
    private const string Area = "session";

    /// <summary>Messages that may wait for a slow event handler before the channel stops reading.</summary>
    private const int MaxQueuedMessages = 256;

    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(5);

    /// <summary>From main.cpp:681.</summary>
    private static readonly TimeSpan BatteryTimeout = TimeSpan.FromSeconds(2);

    /// <summary>A real echo was measured at 0.9 seconds.</summary>
    private static readonly TimeSpan EchoTimeout = TimeSpan.FromSeconds(3);

    /// <summary>A connection that lasted this long counts as a success, so a flapping one keeps backing off.</summary>
    private static readonly TimeSpan StableTime = TimeSpan.FromSeconds(10);

    private readonly IDeviceWatcher _watcher;
    private readonly IChannelOpener _opener;
    private readonly IDriverStatus _driver;
    private readonly TimeProvider _clock;
    private readonly Log _log;

    private readonly Channel<Action> _queue =
        Channel.CreateUnbounded<Action>(new UnboundedChannelOptions { SingleReader = true });

    private readonly SemaphoreSlim _messageRoom = new(MaxQueuedMessages, MaxQueuedMessages);
    private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile PodState _current = PodState.Empty;
    private int _started;
    private int _disposed;

    // Below here: used only by the loop.
    private readonly List<PodDevice> _devices = [];
    private readonly RetryDelay _retryDelay = new();
    private CancellationTokenSource? _retry;
    private bool _suspended;
    private PodDevice? _lastDevice;
    private Link? _link;
    private Task _lastLinkWork = Task.CompletedTask;
    private SpeechActivity _speech = SpeechActivity.NotSpeaking;

    /// <summary>Touches nothing until <see cref="StartAsync"/>. Create one per process.</summary>
    public PodSession(TimeProvider clock, Log log)
        : this(
            DriverTransport.CreateWatcher(log),
            DriverTransport.CreateOpener(clock, log),
            new DriverStatus(),
            clock,
            log)
    {
    }

    internal PodSession(
        IDeviceWatcher watcher, IChannelOpener opener, IDriverStatus driver, TimeProvider clock, Log log)
    {
        _watcher = watcher;
        _opener = opener;
        _driver = driver;
        _clock = clock;
        _log = log;
    }

    public event Action<PodState>? StateChanged;

    public event Action<SpeechActivity>? SpeechChanged;

    public PodState Current => _current;

    /// <summary>Returns once the session is watching for AirPods, not once they are connected.</summary>
    public Task StartAsync(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        ct.ThrowIfCancellationRequested();
        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            throw new InvalidOperationException("The session is already started.");
        }

        _ = Task.Run(RunAsync, CancellationToken.None);
        TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!Post(() => Start(ready)))
        {
            ready.TrySetResult();
        }

        return ready.Task;
    }

    public Task<CommandResult> SetModeAsync(ListeningMode mode, CancellationToken ct) =>
        SendAsync(Commands.TrySetMode(mode, out byte[]? packet) ? packet : null, hasEcho: true, ct);

    public Task<CommandResult> SetAdaptiveLevelAsync(int level, CancellationToken ct) =>
        SendAsync(Commands.TrySetAdaptiveLevel(level, out byte[]? packet) ? packet : null, hasEcho: true, ct);

    public Task<CommandResult> SetConversationAwarenessAsync(bool enabled, CancellationToken ct) =>
        SendAsync(Commands.SetConversationAwareness(enabled), hasEcho: true, ct);

    public Task<CommandResult> SetOneBudAncAsync(bool enabled, CancellationToken ct) =>
        SendAsync(Commands.SetOneBudAnc(enabled), hasEcho: true, ct);

    public Task<CommandResult> RenameAsync(string name, CancellationToken ct) =>
        SendAsync(Commands.TryRename(name, out byte[]? packet) ? packet : null, hasEcho: false, ct);

    /// <summary>Lets go of the channel and stays disconnected until <see cref="NotifyResumed"/>. Does not wait.</summary>
    public void NotifySuspending() => Post(() =>
    {
        _suspended = true;
        CancelRetry();
        Drop(LinkState.Disconnected);
    });

    /// <summary>Checks what is present now and connects to it. Harmless to call more than once.</summary>
    public void NotifyResumed() => Post(() =>
    {
        _suspended = false;
        _retryDelay.Reset();
        _ = ReconnectAsync();

        async Task ReconnectAsync()
        {
            // Changes during sleep can be missed, so the old list is not trusted.
            await _watcher.RefreshAsync().ConfigureAwait(false);
            Post(() =>
            {
                if (_link is null && _devices.Count == 0)
                {
                    PublishIdle();
                }

                ConnectNext();
            });
        }
    });

    /// <summary>
    /// Disconnects, raises the last events, and waits for the channel to close, for about 2 seconds at most. Do not
    /// wait for this inside an event handler: it waits for the handler.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _watcher.Dispose();
            if (Interlocked.Exchange(ref _started, 1) == 0)
            {
                _stopped.TrySetResult();
            }

            Post(() =>
            {
                CancelRetry();
                Drop(LinkState.Disconnected);
            });
            _queue.Writer.TryComplete();
        }

        await _stopped.Task.ConfigureAwait(false);
    }

    private static bool AlreadyReported(PodState state, IPodMessage setting) => setting switch
    {
        ModeMessage mode => state.Mode == mode.Mode,
        AdaptiveLevelMessage level => state.AdaptiveLevel == level.Level,
        ConversationAwarenessMessage awareness => state.ConversationAwareness == awareness.Enabled,
        OneBudAncMessage oneBud => state.OneBudAnc == oneBud.Enabled,
        _ => false,
    };

    private async Task<CommandResult> SendAsync(byte[]? packet, bool hasEcho, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        ct.ThrowIfCancellationRequested();
        if (packet is null)
        {
            return CommandResult.Rejected;
        }

        // Settings look the same in both directions, so decoding our own message gives the echo.
        PendingCommand command = new(packet, hasEcho ? Messages.Decode(packet) : null);
        return _current.Link == LinkState.Connected && Post(() => TryBegin(command))
            ? await command.WaitAsync(ct).ConfigureAwait(false)
            : CommandResult.NotConnected;
    }

    /// <summary>Queues work for the loop. False if the session has ended and the work will never run.</summary>
    private bool Post(Action work) => _queue.Writer.TryWrite(work);

    private async Task RunAsync()
    {
        await foreach (Action work in _queue.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                work();
            }
            catch (Exception e)
            {
                // One failure must not stop the session. The connection may be half updated, so start it afresh.
                LogFailure("A queued action failed", e);
                if (_link is { } link)
                {
                    End(link, "internal error");
                }
            }
        }

        await _lastLinkWork.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _stopped.TrySetResult();
    }

    // The log itself may be what is failing, for example on a full disk.
    private void LogFailure(string message, Exception failure)
    {
        try
        {
            _log.Write(LogLevel.Error, Area, message, failure);
        }
        catch (Exception)
        {
            // Nowhere left to report it.
        }
    }

    private void Start(TaskCompletionSource ready)
    {
        try
        {
            if (_disposed == 0)
            {
                PublishIdle();
                _watcher.Changed += change => Post(() => OnDeviceChanged(change));

                // A refusal is logged by the watcher and leaves the session disconnected.
                _watcher.Start();
            }
        }
        catch (ObjectDisposedException)
        {
            // Disposed between the check and here.
        }
        finally
        {
            ready.TrySetResult();
        }
    }

    private void OnDeviceChanged(DeviceChange change)
    {
        if (_disposed != 0)
        {
            return;
        }

        if (change.Present)
        {
            // Something new is worth trying at once, ahead of any device that has been failing.
            _devices.Remove(change.Device);
            _devices.Insert(0, change.Device);
            _retryDelay.Reset();
            ConnectNext();
            return;
        }

        _devices.Remove(change.Device);
        if (_devices.Count == 0)
        {
            CancelRetry();
        }

        if (_link is { } link && link.Device.Equals(change.Device))
        {
            Drop(IdleState());
            ConnectNext();
        }
        else if (_link is null)
        {
            // The channel usually ends before Windows reports the removal.
            PublishIdle();
        }
    }

    /// <summary>Connects to the first device, unless there is a connection, none is present, or the PC sleeps.</summary>
    private void ConnectNext()
    {
        if (_link is null && _devices.Count > 0 && !_suspended && _disposed == 0)
        {
            CancelRetry();
            Connect(_devices[0]);
        }
    }

    private void ScheduleRetry(bool stuck)
    {
        CancelRetry();
        if (_devices.Count == 0 || _suspended || _disposed != 0)
        {
            return;
        }

        TimeSpan delay = _retryDelay.Next(stuck);
        CancellationTokenSource retry = new();
        _retry = retry;
        _ = WaitAsync();

        async Task WaitAsync()
        {
            await Task.Delay(delay, _clock, retry.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            Post(() =>
            {
                if (_retry == retry)
                {
                    ConnectNext();
                }
            });
        }
    }

    private void CancelRetry()
    {
        _retry?.Cancel();
        _retry = null;
    }

    private void Connect(PodDevice device)
    {
        // The name and model shown while connecting must not be another set's.
        PodState last = device.Equals(_lastDevice) ? _current : PodState.Empty;
        _lastDevice = device;
        Link link = new(device);
        _link = link;
        Publish(last.AfterLinkLost(LinkState.Connecting) with { ContainerId = device.ContainerId });
        _lastLinkWork = RunLinkAsync(link, _lastLinkWork);
    }

    /// <summary>Opens, reads and closes one channel. Runs outside the loop and never throws.</summary>
    private async Task RunLinkAsync(Link link, Task previous)
    {
        // Opening a channel while the last one is still closing would fail.
        await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        try
        {
            OpenResult open = await _opener.OpenAsync(link.Device, link.Stopped).ConfigureAwait(false);
            if (open.Channel is not { } channel)
            {
                End(link, $"could not open, {open.Status}", open.Status == OpenStatus.Stuck);
                return;
            }

            await using (channel.ConfigureAwait(false))
            {
                Post(() => OnOpened(link, channel));
                ChannelEnd end = await channel
                    .ReceiveAsync(bytes => Receive(link, bytes), link.Stopped).ConfigureAwait(false);
                End(link, $"channel ended, {end}");
            }
        }
        catch (OperationCanceledException)
        {
            // The loop has already let go of this connection.
        }
        catch (Exception e)
        {
            LogFailure("The connection failed", e);
            End(link, "unexpected error");
        }
    }

    /// <summary>Ends a connection that failed or dropped by itself, and tries again later.</summary>
    private void End(Link link, string reason, bool stuck = false) => Post(() =>
    {
        if (link != _link)
        {
            return;
        }

        // If another set is present too, one that never worked must not keep it waiting.
        if (link.Stage != LinkStage.Live && _devices.Remove(link.Device))
        {
            _devices.Add(link.Device);
        }

        Drop(LinkState.Disconnected);
        ScheduleRetry(stuck);

        // Last, so that a failing log cannot keep a dead connection.
        _log.Write(LogLevel.Info, Area, $"Disconnected: {reason}");
    });

    /// <summary>Runs on the channel's thread. The bytes are erased when it returns.</summary>
    private void Receive(Link link, ReadOnlySpan<byte> bytes)
    {
        IPodMessage message = Messages.Decode(bytes);
        switch (message)
        {
            case BleKeysMessage keys:
                // Never requested here; task A6 fetches them.
                keys.Dispose();
                return;
            case UnknownMessage:
                // Common and harmless: settings and reports this app does not use.
                return;
            case MalformedMessage bad:
                _log.Write(LogLevel.Debug, Area, $"Refused opcode {bad.Opcode:X4}, {bad.Length} bytes");
                return;
        }

        // Holds back a flood from the device instead of letting it fill the memory.
        _messageRoom.Wait(link.Stopped);
        if (!Post(() => OnMessage(link, message)))
        {
            _messageRoom.Release();
        }
    }

    private void OnOpened(Link link, IDriverChannel channel)
    {
        if (link != _link)
        {
            return;
        }

        link.Channel = channel;
        link.Stage = LinkStage.WaitingForHandshake;
        Write(link, Commands.Handshake.ToArray());
        After(ReplyTimeout, link, () =>
        {
            if (link.Stage != LinkStage.Live)
            {
                End(link, "no reply");
            }
        });
    }

    private void OnMessage(Link link, IPodMessage message)
    {
        _messageRoom.Release();
        if (link != _link)
        {
            return;
        }

        switch (message)
        {
            case HandshakeReply when link.Stage == LinkStage.WaitingForHandshake:
                link.Stage = LinkStage.WaitingForFeatures;
                Write(link, Commands.SetFeatures.ToArray());
                break;

            case FeaturesReply when link.Stage == LinkStage.WaitingForFeatures:
                GoLive(link);
                break;

            case SpeechMessage speech:
                PublishSpeech(speech.Activity);
                break;

            default:
                link.HasBattery |= message is BatteryMessage;

                // State first, so a caller whose command is confirmed sees the new value.
                Publish(link.State.Apply(_current, message));
                Confirm(link, message);
                break;
        }
    }

    private void GoLive(Link link)
    {
        link.Stage = LinkStage.Live;
        Publish(_current with { Link = LinkState.Connected, Source = StateSource.ControlChannel });
        Write(link, Commands.Subscribe.ToArray());
        After(StableTime, link, _retryDelay.Reset);
        After(BatteryTimeout, link, () =>
        {
            if (!link.HasBattery)
            {
                Write(link, Commands.Subscribe.ToArray());
            }
        });
    }

    private void TryBegin(PendingCommand command)
    {
        try
        {
            Begin(command);
        }
        catch (Exception)
        {
            // The loop reports it; here the caller only needs an answer.
            command.Finish(CommandResult.NotConnected);
            throw;
        }
    }

    private void Begin(PendingCommand command)
    {
        if (!command.IsWaiting)
        {
            return;
        }

        if (_link is not { Stage: LinkStage.Live } link)
        {
            command.Finish(CommandResult.NotConnected);
            return;
        }

        if (command.Echo is { } echo)
        {
            // The old app sent a level only in adaptive mode.
            if (echo is AdaptiveLevelMessage && _current.Mode != ListeningMode.Adaptive)
            {
                command.Finish(CommandResult.Rejected);
                return;
            }

            // Already so, and nothing on its way that would change it. The AirPods might not answer.
            if (AlreadyReported(_current, echo) && !link.Commands.Exists(c => IsSameSetting(c, echo)))
            {
                command.Finish(CommandResult.Confirmed);
                return;
            }

            After(EchoTimeout, link, () =>
            {
                link.Commands.Remove(command);
                command.Finish(CommandResult.TimedOut);
            });
        }

        // Before sending, because the echo can arrive before the write is reported complete. Commands without an
        // echo are listed too, so that a dropped link answers their caller.
        link.Commands.Add(command);
        Write(link, command.Packet, result =>
        {
            if (result != WriteResult.Sent)
            {
                command.Finish(result == WriteResult.TimedOut ? CommandResult.TimedOut : CommandResult.NotConnected);
            }
            else if (command.Echo is null)
            {
                link.Commands.Remove(command);
                command.Finish(CommandResult.SentUnconfirmed);
            }
        });
    }

    private static bool IsSameSetting(PendingCommand command, IPodMessage message) =>
        command.Echo?.GetType() == message.GetType();

    /// <summary>
    /// A report of another value is not a refusal: the old value can still arrive just after a command is sent.
    /// </summary>
    private static void Confirm(Link link, IPodMessage message)
    {
        int confirmed = link.Commands.FindLastIndex(c => message.Equals(c.Echo));
        if (confirmed < 0)
        {
            return;
        }

        link.Commands[confirmed].Finish(CommandResult.Confirmed);
        for (int i = confirmed; i >= 0; i--)
        {
            PendingCommand command = link.Commands[i];
            if (IsSameSetting(command, message))
            {
                // Earlier ones were sent, then replaced by this one, for example while dragging a slider.
                command.Finish(CommandResult.SentUnconfirmed);
                link.Commands.RemoveAt(i);
            }
        }
    }

    /// <summary>Lets go of the connection, if any. Its own task closes the channel.</summary>
    private void Drop(LinkState state)
    {
        if (_link is not { } link)
        {
            return;
        }

        _link = null;
        link.Stop();
        Publish(_current.AfterLinkLost(state));

        // After the state, as the contract requires.
        PublishSpeech(SpeechActivity.NotSpeaking);
        link.Commands.ForEach(c => c.Finish(CommandResult.NotConnected));
    }

    private LinkState IdleState() => _driver.IsDriverMissing() ? LinkState.NoDriver : LinkState.Disconnected;

    private void PublishIdle() => Publish(_current with { Link = IdleState() });

    /// <summary>Sends without holding up the loop. A failed write ends the connection.</summary>
    private void Write(Link link, byte[] message, Action<WriteResult>? onDone = null)
    {
        _ = WriteAsync();

        async Task WriteAsync()
        {
            try
            {
                WriteResult result = await link.Channel!.WriteAsync(message, link.Stopped).ConfigureAwait(false);
                Post(() =>
                {
                    onDone?.Invoke(result);
                    if (result != WriteResult.Sent)
                    {
                        End(link, $"write failed, {result}");
                    }
                });
            }
            catch (OperationCanceledException)
            {
                // The connection has ended, and with it everything that waited for this.
            }
        }
    }

    /// <summary>Queues <paramref name="work"/> after a delay, unless the connection has ended by then.</summary>
    private void After(TimeSpan delay, Link link, Action work)
    {
        _ = WaitAsync();

        async Task WaitAsync()
        {
            await Task.Delay(delay, _clock, link.Stopped)
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            Post(() =>
            {
                if (link == _link)
                {
                    work();
                }
            });
        }
    }

    private void Publish(PodState state)
    {
        if (state != _current)
        {
            _current = state;
            Raise(StateChanged, state);
        }
    }

    private void PublishSpeech(SpeechActivity activity)
    {
        if (activity != _speech)
        {
            _speech = activity;
            Raise(SpeechChanged, activity);
        }
    }

    // One faulty handler must not end the session.
    private void Raise<T>(Action<T>? handlers, T value)
    {
        foreach (Action<T> handler in Delegate.EnumerateInvocationList(handlers))
        {
            try
            {
                handler(value);
            }
            catch (Exception e)
            {
                LogFailure("An event handler failed", e);
            }
        }
    }
}
