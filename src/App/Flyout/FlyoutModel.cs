using AirpodController.App.Tray;
using AirpodController.Contracts;

namespace AirpodController.App.Flyout;

/// <summary>
/// Turns the session into a <see cref="FlyoutView"/>. A control shows the chosen value while its command is
/// pending, then settles on whatever the AirPods report. Use it on the UI thread only.
/// </summary>
internal sealed class FlyoutModel
{
    // Ported from Main.qml:186-190: dragging the slider must not send a command per pixel.
    private static readonly TimeSpan LevelDelay = TimeSpan.FromMilliseconds(500);

    private const int MergeWithin = 3;

    private readonly IPodSession _session;
    private readonly Pending<ListeningMode> _mode = new();
    private readonly Pending<int> _level = new();
    private readonly Pending<bool> _awareness = new();
    private CancellationTokenSource? _levelDelay;
    private PodState? _lastBattery;
    private DateTimeOffset _lastBatteryAt;
    private string? _problem;
    private bool _connecting;

    /// <param name="session">The AirPods.</param>
    /// <param name="post">Runs an action on the UI thread.</param>
    public FlyoutModel(IPodSession session, Action<Action> post)
    {
        _session = session;
        session.StateChanged += state => post(() => OnState(state));
        OnState(session.Current);
    }

    public event Action? Changed;

    public FlyoutView View => Build(_session.Current);

    public Task SelectModeAsync(ListeningMode mode) =>
        SendAsync(_mode, mode, () => _session.SetModeAsync(mode, CancellationToken.None), "change the mode");

    public Task SetAwarenessAsync(bool enabled) => SendAsync(
        _awareness,
        enabled,
        () => _session.SetConversationAwarenessAsync(enabled, CancellationToken.None),
        "change Conversation Awareness");

    /// <summary>True once connected.</summary>
    public async Task<bool> ConnectAsync()
    {
        _connecting = true;
        _problem = null;
        Changed?.Invoke();
        CommandResult result = await _session.ConnectAsync(CancellationToken.None);
        _connecting = false;
        bool connected = result == CommandResult.Confirmed;
        _problem = connected ? null : "Couldn't connect. Check that the AirPods are out of their case and nearby.";
        Changed?.Invoke();
        return connected;
    }

    /// <summary>Sends the level once it has stopped changing.</summary>
    public async Task SetLevelAsync(int level)
    {
        _levelDelay?.Cancel();
        using CancellationTokenSource delay = new();
        _levelDelay = delay;
        try
        {
            await Task.Delay(LevelDelay, delay.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        _levelDelay = null;
        await SendAsync(
            _level, level, () => _session.SetAdaptiveLevelAsync(level, CancellationToken.None), "change the adaptive level");
    }

    public void DismissProblem() => _problem = null;

    private async Task SendAsync<T>(Pending<T> pending, T value, Func<Task<CommandResult>> send, string what)
        where T : struct
    {
        int version = pending.Start(value);
        _problem = null;
        Changed?.Invoke();

        CommandResult result = await send();

        // A newer choice for the same control has taken over, so this answer no longer matters.
        if (!pending.Finish(version))
        {
            return;
        }

        _problem = result switch
        {
            CommandResult.Confirmed or CommandResult.SentUnconfirmed => null,
            CommandResult.NotConnected => $"Couldn't {what} because the AirPods disconnected.",
            CommandResult.Rejected => $"These AirPods can't {what}.",
            _ => $"Couldn't {what}. The AirPods didn't answer.",
        };
        Changed?.Invoke();
    }

    private void OnState(PodState state)
    {
        if (HasBattery(state))
        {
            _lastBattery = state;
            _lastBatteryAt = DateTimeOffset.UtcNow;
        }

        Changed?.Invoke();
    }

    private FlyoutView Build(PodState state)
    {
        bool connected = state.Link == LinkState.Connected;
        bool live = connected || state.Source == StateSource.BleBroadcast;
        bool remembered = !live && _lastBattery is not null;
        ListeningMode mode = _mode.Value ?? state.Mode;
        return new FlyoutView
        {
            Title = TrayText.CleanName(state.Name),
            Status = Status(state) + (remembered ? $" · Battery seen {Age(DateTimeOffset.UtcNow - _lastBatteryAt)}" : ""),
            Device = live ? Device(state) : remembered ? Device(WithoutLiveDetails(_lastBattery!)) : null,
            Modes = connected ? PodFeatures.Modes(state) : [],
            SelectedMode = mode,
            AdaptiveLevel = connected && mode == ListeningMode.Adaptive ? _level.Value ?? state.AdaptiveLevel ?? 50 : null,
            ConversationAwareness = connected && state.ConversationAwareness is { } on ? _awareness.Value ?? on : null,
            CanConnect = state.Link == LinkState.Disconnected && !_connecting,
            IsBusy = state.Link == LinkState.Connecting || _connecting
                || _mode.Value is not null || _level.Value is not null || _awareness.Value is not null,
            Problem = state.Link == LinkState.NoDriver
                ? "The Bluetooth driver is missing. Run this app's installer again to add it."
                : _problem,
            CanDismissProblem = state.Link != LinkState.NoDriver,
        };
    }

    private static string Status(PodState state) => state switch
    {
        { Link: LinkState.Connected } => "Connected",
        { Link: LinkState.Connecting } => "Connecting",
        { UsedElsewhere: true } => "In use by another device",
        { Source: StateSource.BleBroadcast } => "Nearby",
        { Link: LinkState.NoDriver } => "Driver not installed",
        _ => "Not connected",
    };

    private static DeviceView Device(PodState state)
    {
        if (PodFeatures.IsHeadset(state.Model))
        {
            return new()
            {
                Images = PodImages.For(state.Model),
                IsHeadset = true,
                First = new("Headphones", null, state.Headset),
                Placement = "Headphones",
            };
        }

        // One ring, showing the lower level, unless the pods differ enough to matter.
        bool together = state.Left.Charging == state.Right.Charging
            && (state.Left.Percent, state.Right.Percent) switch
            {
                ({ } left, { } right) => Math.Abs(left - right) <= MergeWithin,
                (null, null) => true,
                _ => false,
            };
        BatteryLevel lower = state.Left.Percent <= state.Right.Percent ? state.Left : state.Right;
        return new()
        {
            Images = PodImages.For(state.Model),
            First = together ? new("Both AirPods", null, lower) : new("Left", "L", state.Left),
            Second = together ? null : new("Right", "R", state.Right),
            Case = new("Case", null, state.Case),
            IsLeftDimmed = state.LeftPlacement is PodPlacement.OutOfEar or PodPlacement.InCase,
            IsRightDimmed = state.RightPlacement is PodPlacement.OutOfEar or PodPlacement.InCase,
            Placement = $"Left {Where(state.LeftPlacement)}, right {Where(state.RightPlacement)}",
        };
    }

    private static string Where(PodPlacement placement) => placement switch
    {
        PodPlacement.InEar => "in ear",
        PodPlacement.OutOfEar => "out of ear",
        PodPlacement.InCase => "in case",
        _ => "position unknown",
    };

    // An old level is still useful; old charging and in-ear states would be misleading.
    private static PodState WithoutLiveDetails(PodState state) => state with
    {
        Left = new(state.Left.Percent, false),
        Right = new(state.Right.Percent, false),
        Case = new(state.Case.Percent, false),
        Headset = new(state.Headset.Percent, false),
        LeftPlacement = PodPlacement.Unknown,
        RightPlacement = PodPlacement.Unknown,
    };

    private static bool HasBattery(PodState state) =>
        (state.Left.Percent ?? state.Right.Percent ?? state.Case.Percent ?? state.Headset.Percent) is not null;

    private static string Age(TimeSpan age) => age switch
    {
        { TotalMinutes: < 1 } => "just now",
        { TotalMinutes: < 2 } => "1 minute ago",
        { TotalHours: < 1 } => $"{(int)age.TotalMinutes} minutes ago",
        { TotalHours: < 2 } => "1 hour ago",
        { TotalDays: < 1 } => $"{(int)age.TotalHours} hours ago",
        _ => "over a day ago",
    };

    private sealed class Pending<T>
        where T : struct
    {
        private int _version;

        public T? Value { get; private set; }

        public int Start(T value)
        {
            Value = value;
            return ++_version;
        }

        public bool Finish(int version)
        {
            if (version != _version)
            {
                return false;
            }

            Value = null;
            return true;
        }
    }
}
