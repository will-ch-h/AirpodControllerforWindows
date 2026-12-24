using System.Threading.Channels;
using AirpodController.Contracts;

namespace AirpodController.Platform.Audio;

/// <summary>Lowers the volume while the wearer speaks, and always gives it back.</summary>
/// <remarks>
/// Ported from mediacontroller.cpp:103-216 with the same constants. New here: the user's own change wins, and the
/// original volume is on disk while lowered, so a crash or a sudden disconnect is repaired once the output is back.
/// Every step runs in order on one queue, so no locks are needed. The timers run only during a change.
/// </remarks>
public sealed class Ducker : IAsyncDisposable
{
    private const float Floor = 0.20f;
    private const float DownStep = 0.09f;
    private const float UpStep = 0.02f;

    // Wider than a device's rounding, narrower than one press of a volume key.
    private const float Tolerance = 0.015f;

    private const string Area = "ducker";

    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(30);

    // Speech reports stop between words, so wait before restoring.
    private static readonly TimeSpan Hold = TimeSpan.FromMilliseconds(1200);

    private readonly Task<IEndpointVolume?> _volumeReady;
    private readonly DuckJournal _journal;
    private readonly TimeProvider _clock;
    private readonly Log _log;
    private readonly Channel<Action<IEndpointVolume>> _queue =
        Channel.CreateUnbounded<Action<IEndpointVolume>>(new UnboundedChannelOptions { SingleReader = true });

    private readonly Task _pump;
    private Duck? _duck;
    private ITimer? _ramp;
    private ITimer? _hold;

    public Ducker(AudioEndpoints endpoints, TimeProvider clock, Log log)
        : this(VolumeOf(endpoints), DuckJournal.DefaultPath, clock, log) => endpoints.OutputsChanged += Repair;

    internal Ducker(Task<IEndpointVolume?> volume, string journalPath, TimeProvider clock, Log log)
    {
        _volumeReady = volume;
        _journal = new DuckJournal(journalPath, log);
        _clock = clock;
        _log = log;
        _pump = Task.Run(PumpAsync);
        Repair();
    }

    /// <summary>The wearer is speaking.</summary>
    public void Lower(string outputId) => Post(volume =>
    {
        StopHold();
        if (_duck is { } old && old.OutputId != outputId)
        {
            RestoreNow(volume);
        }

        if (_duck is null)
        {
            RepairNow(volume);
            if (volume.Get(outputId) is not { } original || original <= Tolerance)
            {
                return;
            }

            _duck = new Duck(outputId, original);
            _journal.Save(new DuckRecord(outputId, original, original * Floor));
        }

        if (!_duck.UserTookOver)
        {
            _duck.Target = _duck.Original * Floor;
            StartRamp();
        }
    });

    /// <summary>The wearer stopped speaking. Restores gently unless speech starts again soon.</summary>
    public void Release() => Post(_ =>
    {
        if (_duck is not null)
        {
            StopHold();
            _hold = _clock.CreateTimer(_ => Post(EndHold), null, Hold, Timeout.InfiniteTimeSpan);
        }
    });

    /// <summary>Gives the volume back at once.</summary>
    public void Restore() => Post(RestoreNow);

    /// <summary>Restores the volume if it is lowered, then stops.</summary>
    public async ValueTask DisposeAsync()
    {
        Post(RestoreNow);
        _queue.Writer.TryComplete();
        await _pump.ConfigureAwait(false);
    }

    private static async Task<IEndpointVolume?> VolumeOf(AudioEndpoints endpoints) =>
        await endpoints.Api.ConfigureAwait(false);

    private static bool Same(float a, float b) => Math.Abs(a - b) <= Tolerance;

    // Finishes what a crash or a disconnect left behind. Does nothing if there is nothing to finish.
    private void Repair() => Post(volume =>
    {
        if (_duck is null)
        {
            RepairNow(volume);
        }
    });

    private void Post(Action<IEndpointVolume> step) => _queue.Writer.TryWrite(step);

    private async Task PumpAsync()
    {
        IEndpointVolume? volume = await _volumeReady.ConfigureAwait(false);
        await foreach (Action<IEndpointVolume> step in _queue.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            if (volume is null)
            {
                continue;
            }

            try
            {
                step(volume);
            }
            catch (Exception e)
            {
                _log.Write(LogLevel.Error, Area, "A volume step failed", e);
            }
        }
    }

    private void Step(IEndpointVolume volume)
    {
        // A tick can still be queued when the ramp has stopped.
        if (_ramp is null || _duck is not { } duck)
        {
            return;
        }

        if (!StillOurs(volume, duck))
        {
            return;
        }

        float next = duck.Target < duck.Level
            ? Math.Max(duck.Target, duck.Level - DownStep)
            : Math.Min(duck.Target, duck.Level + UpStep);
        if (volume.Set(duck.OutputId, next) is not { } actual)
        {
            LeaveForRepair(duck);
            return;
        }

        duck.Level = next;
        duck.Actual = actual;
        if (next == duck.Target)
        {
            StopRamp();
            if (next == duck.Original)
            {
                Finish();
            }
        }
    }

    private void EndHold(IEndpointVolume volume)
    {
        if (_hold is null || _duck is not { } duck)
        {
            return;
        }

        StopHold();
        if (duck.UserTookOver)
        {
            _duck = null;
        }
        else
        {
            duck.Target = duck.Original;
            StartRamp();
        }
    }

    private void RestoreNow(IEndpointVolume volume)
    {
        StopHold();
        StopRamp();
        if (_duck is not { } duck)
        {
            return;
        }

        if (duck.UserTookOver)
        {
            _duck = null;
        }
        else if (StillOurs(volume, duck))
        {
            if (volume.Set(duck.OutputId, duck.Original) is null)
            {
                LeaveForRepair(duck);
            }
            else
            {
                Finish();
            }
        }
        else if (duck.UserTookOver)
        {
            _duck = null;
        }
    }

    // False if the output is gone, or if the user changed the volume. Their choice then stands until they stop speaking.
    private bool StillOurs(IEndpointVolume volume, Duck duck)
    {
        if (volume.Get(duck.OutputId) is not { } now)
        {
            LeaveForRepair(duck);
            return false;
        }

        if (Same(now, duck.Actual))
        {
            return true;
        }

        StopRamp();
        duck.UserTookOver = true;
        _journal.Clear();
        return false;
    }

    private void LeaveForRepair(Duck duck)
    {
        StopHold();
        StopRamp();
        _journal.Save(new DuckRecord(duck.OutputId, duck.Original, duck.Actual));
        _duck = null;
    }

    private void RepairNow(IEndpointVolume volume)
    {
        // The output may not be connected yet; the record then waits for it.
        if (_journal.Current is not { } left || volume.Get(left.OutputId) is not { } now)
        {
            return;
        }

        if (Same(now, left.Lowered) && volume.Set(left.OutputId, left.Original) is null)
        {
            return;
        }

        _journal.Clear();
    }

    private void Finish()
    {
        _duck = null;
        _journal.Clear();
    }

    private void StartRamp() => _ramp ??= _clock.CreateTimer(_ => Post(Step), null, TimeSpan.Zero, Tick);

    private void StopRamp()
    {
        _ramp?.Dispose();
        _ramp = null;
    }

    private void StopHold()
    {
        _hold?.Dispose();
        _hold = null;
    }

    private sealed class Duck(string outputId, float original)
    {
        public string OutputId { get; } = outputId;

        public float Original { get; } = original;

        public float Target { get; set; } = original;

        /// <summary>The level we last asked for.</summary>
        public float Level { get; set; } = original;

        /// <summary>The level the device settled on.</summary>
        public float Actual { get; set; } = original;

        public bool UserTookOver { get; set; }
    }
}
