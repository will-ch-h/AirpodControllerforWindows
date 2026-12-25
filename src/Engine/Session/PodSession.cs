using System.Threading.Channels;
using AirpodController.Contracts;
using AirpodController.Engine.Ble;
using AirpodController.Engine.Interop;
using AirpodController.Engine.Keys;
using AirpodController.Engine.Transport;
using AirpodController.Protocol;

namespace AirpodController.Engine.Session;

/// <summary>The real session, over the driver's control channel.</summary>
/// <remarks>
/// Ported from main.cpp:206-328, 486-541 and 595-783. One loop owns all state: device changes, messages, timers and
/// commands are queued to it, so nothing here needs a lock and events are raised in order. Work that waits runs
/// outside the loop and queues its result; anything from a connection that has since ended is ignored.
/// Opening the channel pulls the AirPods away from whatever they are connected to. So it opens one by itself only if
/// Windows is already connected to them or they are connected to nothing; otherwise only when the user asks.
/// While there is no connection, battery levels come from the AirPods' own broadcasts, if their keys are stored.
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

    /// <summary>Broadcasts come every few seconds at most. After this much silence the levels are no longer shown.</summary>
    private static readonly TimeSpan BroadcastLifetime = TimeSpan.FromSeconds(30);

    /// <summary>
    /// When another device takes over, the channel can end before Windows notices, so its answer is not trusted yet.
    /// </summary>
    private static readonly TimeSpan HandoverTime = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long the AirPods must say the same before it counts. They are connected to nothing for a moment while
    /// they move to another device, and can still say they are connected just after they were.
    /// </summary>
    private static readonly TimeSpan FreeTime = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan UsedTime = TimeSpan.FromSeconds(3);

    /// <summary>Failed attempts are repeated for this long after the user asks to connect.</summary>
    private static readonly TimeSpan RequestTime = TimeSpan.FromSeconds(20);

    private readonly IDeviceWatcher _watcher;
    private readonly IPodConnections _connections;
    private readonly IChannelOpener _opener;
    private readonly IDriverStatus _driver;
    private readonly KeyStore _keys;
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
    private bool _watching;

    /// <summary>Set while the user waits for a connection.</summary>
    private ConnectRequest? _request;

    /// <summary>What the last broadcasts said, and since when.</summary>
    private PodUse _use;
    private long _useSince;

    /// <summary>The set that the name and model in the state belong to.</summary>
    private string? _shownSet;

    /// <summary>The sets with stored keys.</summary>
    private readonly HashSet<string> _knownSets = [];
    private BroadcastScan? _scan;
    private bool _scanFailed;
    private long? _lastBroadcast;

    /// <summary>What was heard since the last connection, to notice keys that have stopped working.</summary>
    private readonly HashSet<string> _heardSets = [];
    private bool _heardUnknown;
    private Link? _link;
    private Task _lastLinkWork = Task.CompletedTask;
    private SpeechActivity _speech = SpeechActivity.NotSpeaking;

    /// <summary>Touches nothing until <see cref="StartAsync"/>. Create one per process.</summary>
    public PodSession(TimeProvider clock, Log log)
        : this(
            DriverTransport.CreateWatcher(log),
            DriverTransport.CreateConnections(log),
            DriverTransport.CreateOpener(clock, log),
            new DriverStatus(),
            KeyStore.ForCurrentUser(log),
            clock,
            log)
    {
    }

    internal PodSession(
        IDeviceWatcher watcher,
        IPodConnections connections,
        IChannelOpener opener,
        IDriverStatus driver,
        KeyStore keys,
        TimeProvider clock,
        Log log)
    {
        _watcher = watcher;
        _connections = connections;
        _opener = opener;
        _driver = driver;
        _keys = keys;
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

    public async Task<CommandResult> ConnectAsync(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        ct.ThrowIfCancellationRequested();
        TaskCompletionSource<CommandResult> done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        return _started != 0 && Post(() => Request(done))
            ? await done.Task.WaitAsync(ct).ConfigureAwait(false)
            : CommandResult.NotConnected;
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
        Answer(CommandResult.NotConnected);
        Drop(LinkState.Disconnected);
    });

    /// <summary>Checks what is present now and connects to it. Harmless to call more than once.</summary>
    public void NotifyResumed() => Post(() =>
    {
        _suspended = false;
        _scanFailed = false;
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
    /// Deletes the stored keys of all AirPods, which ends battery levels from broadcasts. The next connection
    /// fetches and stores them again. False if the file could not be deleted or the session is not running.
    /// </summary>
    public Task<bool> ForgetKeysAsync()
    {
        TaskCompletionSource<bool> done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        return _started != 0 && Post(Forget) ? done.Task : Task.FromResult(false);

        void Forget()
        {
            _knownSets.Clear();
            if (_link is { } link)
            {
                // An answer that is already on its way must not bring them back.
                link.KeysChecked = true;
                link.WantsKeys = false;
            }

            done.TrySetResult(_keys.Clear());
        }
    }

    /// <summary>
    /// Disconnects, raises the last events, and waits for the channel to close, for about 2 seconds at most. Do not
    /// wait for this inside an event handler: it waits for the handler.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _watcher.Dispose();
            _connections.Dispose();
            if (Interlocked.Exchange(ref _started, 1) == 0)
            {
                _stopped.TrySetResult();
            }

            Post(() =>
            {
                CancelRetry();
                Answer(CommandResult.NotConnected);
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

                // After every action, so that no change of state can leave it running, or not running, by mistake.
                UpdateScan();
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
                LoadKnownSets();
                _watching = true;
                _connections.Changed += device => Post(() => OnConnectionChanged(device));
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
            _connections.Follow(change.Device);
            _retryDelay.Reset();
            _scanFailed = false;
            ConnectNext();
            return;
        }

        _devices.Remove(change.Device);
        _connections.Unfollow(change.Device);
        if (_request is { } request && request.Device.Equals(change.Device))
        {
            Answer(CommandResult.NotConnected);
        }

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

    private void OnConnectionChanged(PodDevice device)
    {
        if (_devices.Contains(device) && _connections.IsConnected(device))
        {
            _retryDelay.Reset();
            ConnectNext();
        }
    }

    /// <summary>Connects to the first device that may be, unless there is a connection or the PC sleeps.</summary>
    private void ConnectNext()
    {
        if (_link is null && !_suspended && _disposed == 0 && _devices.Find(MayConnect) is { } device)
        {
            CancelRetry();
            Connect(device);
        }
    }

    /// <summary>False if connecting could take the AirPods from another device without the user asking.</summary>
    private bool MayConnect(PodDevice device) =>
        (_request is { } request && request.Device.Equals(device))
        || _connections.IsConnected(device)
        || (device.SetId == _shownSet && HasSaid(PodUse.Free, FreeTime));

    private bool HasSaid(PodUse use, TimeSpan time) =>
        _lastBroadcast is not null && _use == use && _clock.GetElapsedTime(_useSince) >= time;

    /// <summary>The user wants a connection now, whatever the AirPods are doing.</summary>
    private void Request(TaskCompletionSource<CommandResult> done)
    {
        if (_link is { Stage: LinkStage.Live })
        {
            done.TrySetResult(CommandResult.Confirmed);
            return;
        }

        PodDevice? device = _link?.Device ?? _devices.Find(d => d.SetId == _shownSet) ?? _devices.FirstOrDefault();
        if (device is null || _suspended || _disposed != 0)
        {
            done.TrySetResult(CommandResult.NotConnected);
            return;
        }

        // A second press replaces the first and answers it.
        Answer(CommandResult.NotConnected);
        ConnectRequest request = new(device, done);
        _request = request;
        _retryDelay.Reset();
        ConnectNext();
        _ = ExpireAsync();

        async Task ExpireAsync()
        {
            await Task.Delay(RequestTime, _clock).ConfigureAwait(false);
            Post(() =>
            {
                if (request == _request)
                {
                    Answer(CommandResult.TimedOut);
                }
            });
        }
    }

    private void Answer(CommandResult result)
    {
        ConnectRequest? request = _request;
        _request = null;
        request?.Done.TrySetResult(result);
    }

    private void ScheduleRetry(bool stuck, TimeSpan atLeast)
    {
        CancelRetry();
        if (_devices.Count == 0 || _suspended || _disposed != 0)
        {
            return;
        }

        TimeSpan delay = _retryDelay.Next(stuck);
        delay = delay < atLeast ? atLeast : delay;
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
                    _retry = null;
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
        PodState last = device.SetId == _shownSet ? _current : PodState.Empty;
        _shownSet = device.SetId;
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
        ScheduleRetry(stuck, link.Stage == LinkStage.Live ? HandoverTime : TimeSpan.Zero);

        // Last, so that a failing log cannot keep a dead connection.
        _log.Write(LogLevel.Info, Area, $"Disconnected: {reason}");
    });

    /// <summary>Runs on the channel's thread. The bytes are erased when it returns.</summary>
    private void Receive(Link link, ReadOnlySpan<byte> bytes)
    {
        IPodMessage message = Messages.Decode(bytes);
        switch (message)
        {
            case BleKeysMessage keys when !link.WantsKeys:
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
        bool queued = false;
        try
        {
            _messageRoom.Wait(link.Stopped);
            queued = Post(() => OnMessage(link, message));
            if (!queued)
            {
                _messageRoom.Release();
            }
        }
        finally
        {
            if (!queued)
            {
                (message as IDisposable)?.Dispose();
            }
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

        // Erases keys however this ends.
        using IDisposable? secret = message as IDisposable;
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

            case BleKeysMessage keys:
                StoreKeys(link, keys);
                break;

            default:
                link.HasBattery |= message is BatteryMessage;
                if (link.HasBattery && link.Stage == LinkStage.Live)
                {
                    RequestKeysIfNeeded(link);
                }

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
        Answer(CommandResult.Confirmed);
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
        _scanFailed = false;
        link.Stop();
        Publish(_current.AfterLinkLost(state));

        // After the state, as the contract requires.
        PublishSpeech(SpeechActivity.NotSpeaking);
        link.Commands.ForEach(c => c.Finish(CommandResult.NotConnected));
    }

    /// <summary>Asks for the keys if there are none, or if those we have no longer match what is broadcast.</summary>
    /// <remarks>Ported from main.cpp:278-287, which asked on every connection.</remarks>
    private void RequestKeysIfNeeded(Link link)
    {
        if (link.KeysChecked)
        {
            return;
        }

        link.KeysChecked = true;
        string set = link.Device.SetId;

        // Unknown AirPods may well be a stranger's. Then this asks once more than needed, which does no harm.
        bool outOfDate = _heardUnknown && !_heardSets.Contains(set);
        _heardUnknown = false;
        _heardSets.Clear();
        if (!_knownSets.Contains(set) || outOfDate)
        {
            link.WantsKeys = true;
            Write(link, Commands.RequestBleKeys.ToArray());
        }
    }

    private void StoreKeys(Link link, BleKeysMessage keys)
    {
        // Asked for once, so a second answer is not from us.
        if (link.WantsKeys)
        {
            link.WantsKeys = false;
            if (_keys.Save(link.Device.SetId, keys))
            {
                _knownSets.Add(link.Device.SetId);
                _log.Write(LogLevel.Info, Area, "Broadcast keys stored");
            }
        }
    }

    private void LoadKnownSets()
    {
        List<PodKeys> stored = _keys.Load();
        _knownSets.Clear();
        _knownSets.UnionWith(stored.Select(k => k.SetId));
        stored.ForEach(k => k.Dispose());
    }

    /// <summary>Listens exactly while there is no connection and something to recognise.</summary>
    private void UpdateScan()
    {
        bool wanted = _watching && _disposed == 0 && !_suspended && _link is null && _knownSets.Count > 0;
        if (!wanted)
        {
            StopScan();
        }
        else if (_scan is null && !_scanFailed)
        {
            StartScan();
        }
    }

    private void StartScan()
    {
        List<PodKeys> stored = _keys.Load();
        try
        {
            // The file may have been deleted or damaged since. The next connection then asks for the keys again.
            _knownSets.IntersectWith(stored.Select(k => k.SetId));
            if (_knownSets.Count == 0)
            {
                return;
            }

            BroadcastScan? scan = null;
            scan = BroadcastScan.TryStart(
                stored,
                broadcast => Post(() => OnBroadcast(scan, broadcast)),
                () => Post(() => OnScanFailed(scan)),
                _log);
            _scan = scan;

            // Tried again after the next arrival, dropped connection or resume, not on a timer.
            _scanFailed = scan is null;
        }
        finally
        {
            stored.ForEach(k => k.Dispose());
        }
    }

    private void StopScan()
    {
        if (_scan is { } scan)
        {
            _scan = null;
            scan.Dispose();
            _heardUnknown |= scan.HeardUnknown;
            ForgetBroadcast();
        }
    }

    private void OnScanFailed(BroadcastScan? scan)
    {
        if (scan is not null && scan == _scan)
        {
            _log.Write(LogLevel.Info, Area, "Windows stopped listening for broadcasts");
            _scanFailed = true;
            StopScan();
        }
    }

    private void OnBroadcast(BroadcastScan? scan, Broadcast broadcast)
    {
        if (scan is null || scan != _scan)
        {
            return;
        }

        _heardSets.Add(broadcast.SetId);

        // With two sets nearby, stay with the one already shown.
        bool isFirst = _lastBroadcast is null;
        if (!isFirst && broadcast.SetId != _shownSet)
        {
            return;
        }

        _lastBroadcast = _clock.GetTimestamp();

        // In the case they are put away, whatever they still say about a connection.
        PodUse use = broadcast.Message.IsSenderInCase ? PodUse.Unknown : broadcast.Message.Use;
        if (isFirst || use != _use)
        {
            _use = use;
            _useSince = _lastBroadcast.Value;
        }

        PodState last = broadcast.SetId == _shownSet ? _current : PodState.Empty with { Link = _current.Link };
        _shownSet = broadcast.SetId;
        PodDevice? device = _devices.Find(d => d.SetId == broadcast.SetId);
        Publish(PodStateBuilder.Apply(last, broadcast.Message, broadcast.Battery) with
        {
            UsedElsewhere = device is not null && HasSaid(PodUse.Connected, UsedTime) && !_connections.IsConnected(device),
        });
        if (isFirst)
        {
            ExpireAfter(BroadcastLifetime, scan);
        }

        // A retry that is already waiting keeps failed attempts apart.
        if (_retry is null)
        {
            ConnectNext();
        }
    }

    /// <summary>One wait at a time: when it ends, it either clears the levels or waits for what is left.</summary>
    private void ExpireAfter(TimeSpan delay, BroadcastScan scan)
    {
        _ = WaitAsync();

        async Task WaitAsync()
        {
            await Task.Delay(delay, _clock).ConfigureAwait(false);
            Post(() =>
            {
                if (scan != _scan || _lastBroadcast is not { } last)
                {
                    return;
                }

                TimeSpan left = BroadcastLifetime - _clock.GetElapsedTime(last);
                if (left > TimeSpan.Zero)
                {
                    ExpireAfter(left, scan);
                }
                else
                {
                    ForgetBroadcast();
                }
            });
        }
    }

    // Old levels must not look current. The name and model stay, as after a dropped connection.
    private void ForgetBroadcast()
    {
        _lastBroadcast = null;
        if (_current.Source == StateSource.BleBroadcast)
        {
            Publish(_current.AfterLinkLost(_current.Link));
        }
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

    private sealed record ConnectRequest(PodDevice Device, TaskCompletionSource<CommandResult> Done);
}
