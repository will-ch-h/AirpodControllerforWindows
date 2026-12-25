namespace AirpodController.Contracts.Testing;

public enum FakeScenario
{
    /// <summary>Connects and stays connected with both pods in.</summary>
    Connect,

    /// <summary>Connects, then loses battery until the left pod is unknown.</summary>
    Drain,

    /// <summary>Right pod comes out, then goes back in.</summary>
    OnePodOut,

    /// <summary>Both pods in and out of the case, dropping the link, ending connected.</summary>
    FastCaseInOut,

    /// <summary>The user changes mode on the stem.</summary>
    ModeChangedOnStem,

    /// <summary>The wearer speaks, then stops.</summary>
    Speech,

    /// <summary>The link drops while the wearer is speaking.</summary>
    DropWhileSpeaking,

    NoDriver,

    /// <summary>Connects, but commands get no answer.</summary>
    CommandTimeout,

    /// <summary>Control channel down; battery comes from broadcasts.</summary>
    BleOnly,

    /// <summary>Nearby and connected to another device until asked to connect.</summary>
    UsedElsewhere,

    /// <summary>AirPods Max: one battery, no pods or case.</summary>
    Headset,
}

/// <summary>A scripted stand-in for the real session, so the app can be built and tested without hardware.</summary>
/// <remarks>With a <see cref="ManualClock"/>, events are raised on the thread that advances it.</remarks>
public sealed class FakePodSession : IPodSession
{
    public static readonly TimeSpan EchoDelay = TimeSpan.FromMilliseconds(40);
    public static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(500);
    private static readonly Guid Container = new("5f0c5d0e-0000-4000-8000-000000000001");

    private readonly TimeProvider _clock;
    private readonly FakeScenario _scenario;
    private readonly Lock _publish = new();
    private readonly CancellationTokenSource _stop = new();
    private volatile PodState _current = PodState.Empty;
    private SpeechActivity _speech;
    private bool _answers = true;
    private int _disposed;

    public FakePodSession(FakeScenario scenario = FakeScenario.Connect, TimeProvider? clock = null)
    {
        _scenario = scenario;
        _clock = clock ?? TimeProvider.System;
    }

    public event Action<PodState>? StateChanged;

    public event Action<SpeechActivity>? SpeechChanged;

    public PodState Current => _current;

    public int SuspendCount { get; private set; }

    public int ResumeCount { get; private set; }

    /// <summary>Completes when the script ends. The session stays usable afterwards.</summary>
    public Task Script { get; private set; } = Task.CompletedTask;

    public Task StartAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        Script = RunAsync();
        return Task.CompletedTask;
    }

    public async Task<CommandResult> ConnectAsync(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        ct.ThrowIfCancellationRequested();
        if (_current.Link == LinkState.NoDriver)
        {
            return CommandResult.NotConnected;
        }

        if (_current.Link == LinkState.Disconnected)
        {
            await LinkUpAsync().ConfigureAwait(false);
        }

        return CommandResult.Confirmed;
    }

    public Task<CommandResult> SetModeAsync(ListeningMode mode, CancellationToken ct) =>
        SendAsync(
            mode is > ListeningMode.Unknown and <= ListeningMode.Adaptive,
            s => s with { Mode = mode },
            ct);

    public Task<CommandResult> SetAdaptiveLevelAsync(int level, CancellationToken ct) =>
        SendAsync(level is >= 0 and <= 100, s => s with { AdaptiveLevel = level }, ct);

    public Task<CommandResult> SetConversationAwarenessAsync(bool enabled, CancellationToken ct) =>
        SendAsync(true, s => s with { ConversationAwareness = enabled }, ct);

    public Task<CommandResult> SetOneBudAncAsync(bool enabled, CancellationToken ct) =>
        SendAsync(true, s => s with { OneBudAnc = enabled }, ct);

    public Task<CommandResult> RenameAsync(string name, CancellationToken ct) =>
        SendAsync(!string.IsNullOrWhiteSpace(name), echo: null, ct);

    public void NotifySuspending() => SuspendCount++;

    public void NotifyResumed() => ResumeCount++;

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _stop.CancelAsync().ConfigureAwait(false);
        await Script.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _stop.Dispose();
    }

    private async Task<CommandResult> SendAsync(
        bool valid, Func<PodState, PodState>? echo, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        ct.ThrowIfCancellationRequested();
        if (!valid)
        {
            return CommandResult.Rejected;
        }

        if (_current.Link != LinkState.Connected)
        {
            return CommandResult.NotConnected;
        }

        if (echo is null)
        {
            return CommandResult.SentUnconfirmed;
        }

        if (!_answers)
        {
            await Task.Delay(CommandTimeout, _clock, ct).ConfigureAwait(false);
            return CommandResult.TimedOut;
        }

        await Task.Delay(EchoDelay, _clock, ct).ConfigureAwait(false);
        lock (_publish)
        {
            if (_current.Link != LinkState.Connected)
            {
                return CommandResult.NotConnected;
            }

            Publish(echo);
        }

        return CommandResult.Confirmed;
    }

    private async Task RunAsync()
    {
        switch (_scenario)
        {
            case FakeScenario.NoDriver:
                Publish(s => s.AfterLinkLost(LinkState.NoDriver));
                return;

            case FakeScenario.BleOnly:
            case FakeScenario.UsedElsewhere:
                await Wait().ConfigureAwait(false);
                Publish(s => s with
                {
                    Source = StateSource.BleBroadcast,
                    UsedElsewhere = _scenario == FakeScenario.UsedElsewhere,
                    Name = "My AirPods",
                    Model = PodModel.AirPodsPro2UsbC,
                    Left = new(80, false),
                    Right = new(70, false),
                    Case = new(null, false),
                });
                return;
        }

        await LinkUpAsync().ConfigureAwait(false);

        switch (_scenario)
        {
            case FakeScenario.CommandTimeout:
                _answers = false;
                break;

            case FakeScenario.Drain:
                for (int percent = 80; percent >= 0; percent -= 20)
                {
                    await Wait().ConfigureAwait(false);
                    Publish(s => s with { Left = new(percent, false), Right = new(percent + 5, false) });
                }

                await Wait().ConfigureAwait(false);
                Publish(s => s with { Left = default, LeftPlacement = PodPlacement.Unknown });
                break;

            case FakeScenario.OnePodOut:
                await Wait().ConfigureAwait(false);
                Publish(s => s with { RightPlacement = PodPlacement.OutOfEar });
                await Wait().ConfigureAwait(false);
                Publish(s => s with { RightPlacement = PodPlacement.InEar });
                break;

            case FakeScenario.FastCaseInOut:
                for (int i = 0; i < 10; i++)
                {
                    await Wait().ConfigureAwait(false);
                    Publish(s => s with { LeftPlacement = PodPlacement.InCase, RightPlacement = PodPlacement.InCase });
                    await Wait().ConfigureAwait(false);
                    Publish(s => s.AfterLinkLost(LinkState.Disconnected));
                    await LinkUpAsync().ConfigureAwait(false);
                }

                break;

            case FakeScenario.ModeChangedOnStem:
                await Wait().ConfigureAwait(false);
                Publish(s => s with { Mode = ListeningMode.Transparency });
                break;

            case FakeScenario.Speech:
                await Wait().ConfigureAwait(false);
                PublishSpeech(SpeechActivity.Speaking);
                await Wait().ConfigureAwait(false);
                PublishSpeech(SpeechActivity.NotSpeaking);
                break;

            case FakeScenario.DropWhileSpeaking:
                await Wait().ConfigureAwait(false);
                PublishSpeech(SpeechActivity.Speaking);
                await Wait().ConfigureAwait(false);
                Publish(s => s.AfterLinkLost(LinkState.Disconnected));
                PublishSpeech(SpeechActivity.NotSpeaking);
                break;
        }
    }

    private async Task LinkUpAsync()
    {
        Publish(s => s.AfterLinkLost(LinkState.Connecting));
        await Wait().ConfigureAwait(false);
        Publish(s => _scenario == FakeScenario.Headset ? ConnectedHeadset() : ConnectedPods());
    }

    private static PodState ConnectedPods() => new()
    {
        Link = LinkState.Connected,
        Source = StateSource.ControlChannel,
        ContainerId = Container,
        Name = "My AirPods",
        Model = PodModel.AirPodsPro2UsbC,
        Left = new(85, false),
        Right = new(80, false),
        Case = new(60, true),
        LeftPlacement = PodPlacement.InEar,
        RightPlacement = PodPlacement.InEar,
        Mode = ListeningMode.NoiseCancellation,
        AdaptiveLevel = 50,
        ConversationAwareness = true,
        OneBudAnc = false,
    };

    private static PodState ConnectedHeadset() => new()
    {
        Link = LinkState.Connected,
        Source = StateSource.ControlChannel,
        ContainerId = Container,
        Name = "My AirPods Max",
        Model = PodModel.AirPodsMaxUsbC,
        Headset = new(75, false),
        Mode = ListeningMode.NoiseCancellation,
    };

    private Task Wait() => Task.Delay(Step, _clock, _stop.Token);

    // Raising inside the lock keeps events in order when a command and the script publish together.
    private void Publish(Func<PodState, PodState> change)
    {
        lock (_publish)
        {
            PodState next = change(_current);
            if (next != _current)
            {
                _current = next;
                StateChanged?.Invoke(next);
            }
        }
    }

    private void PublishSpeech(SpeechActivity activity)
    {
        lock (_publish)
        {
            if (_speech != activity)
            {
                _speech = activity;
                SpeechChanged?.Invoke(activity);
            }
        }
    }
}
