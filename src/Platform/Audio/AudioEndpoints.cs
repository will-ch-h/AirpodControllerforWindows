using System.Threading.Channels;
using AirpodController.Contracts;
using AirpodController.Platform.Interop;

namespace AirpodController.Platform.Audio;

/// <summary>Follows the default output and moves it to the AirPods.</summary>
/// <remarks>
/// Replaces mediacontroller.cpp:220-244, which retried 8 times. Windows creates the AirPods' output a few seconds after
/// the control channel connects; this waits for its notification. All audio calls run on the thread pool.
/// </remarks>
public sealed class AudioEndpoints : IAudioEndpoints, IDisposable
{
    /// <summary>As long as the old app kept trying.</summary>
    private static readonly TimeSpan AppearTimeout = TimeSpan.FromSeconds(12);

    /// <summary>How long to hold out for the stereo output when only the hands-free one has appeared.</summary>
    private static readonly TimeSpan StereoTimeout = TimeSpan.FromSeconds(2);

    private const string Area = "audio";

    private readonly TimeProvider _clock;
    private readonly Log _log;
    private readonly Task<AudioApi?> _api;

    // One pending refresh is enough, however many notifications arrive.
    private readonly Channel<bool> _refresh = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    private TaskCompletionSource _changed = NewSignal();
    private volatile Holder _default = new(null);

    public AudioEndpoints(TimeProvider clock, Log log)
    {
        _clock = clock;
        _log = log;
        _api = Task.Run(Open);
        _ = Task.Run(PumpAsync);
    }

    public event Action? DefaultOutputChanged;

    /// <summary>Any output came, went or became the default. Raised off the UI thread.</summary>
    internal event Action? OutputsChanged;

    internal Task<AudioApi?> Api => _api;

    public bool IsDefaultOutput(Guid containerId) => FindDefaultOutput(containerId) is not null;

    public async Task<bool> MakeDefaultOutputAsync(Guid containerId, CancellationToken ct)
    {
        if (await _api.WaitAsync(ct).ConfigureAwait(false) is not { } api)
        {
            return false;
        }

        long start = _clock.GetTimestamp();
        while (true)
        {
            // Taken before looking, so a change during the look is not missed.
            Task changed = Volatile.Read(ref _changed).Task;
            List<AudioOutput> outputs = await Task.Run(api.ActiveOutputs, ct).ConfigureAwait(false);
            outputs.RemoveAll(o => o.ContainerId != containerId);
            TimeSpan waited = _clock.GetElapsedTime(start);
            int stereo = outputs.FindIndex(o => !o.HandsFree);
            if (stereo >= 0 || (outputs.Count > 0 && waited >= StereoTimeout))
            {
                AudioOutput chosen = outputs[Math.Max(stereo, 0)];
                ct.ThrowIfCancellationRequested();
                bool ok = chosen.Id == _default.Output?.Id
                    || await Task.Run(() => PolicyConfig.SetDefaultOutput(chosen.Id), ct).ConfigureAwait(false);
                _log.Write(ok ? LogLevel.Info : LogLevel.Warning, Area, ok ? "AirPods are the output" : "Windows refused");
                return ok;
            }

            if (waited >= AppearTimeout)
            {
                _log.Write(LogLevel.Warning, Area, "The AirPods' output never appeared");
                return false;
            }

            TimeSpan limit = (outputs.Count > 0 ? StereoTimeout : AppearTimeout) - waited;
            try
            {
                await changed.WaitAsync(limit, _clock, ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // Looks once more, then decides.
            }
        }
    }

    public void Dispose()
    {
        _refresh.Writer.TryComplete();
        if (_api.IsCompletedSuccessfully)
        {
            _api.Result?.Unsubscribe();
        }
    }

    /// <summary>The default output's id if it belongs to this device, or null.</summary>
    internal string? FindDefaultOutput(Guid containerId) =>
        _default.Output is { } output && output.ContainerId == containerId ? output.Id : null;

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private AudioApi? Open()
    {
        AudioApi? api = AudioApi.Create();

        // Subscribes before the first look, so a change in between is not missed.
        if (api is null || !api.Subscribe(() => _refresh.Writer.TryWrite(true)))
        {
            _log.Write(LogLevel.Error, Area, "Windows audio is not available");
            return null;
        }

        _refresh.Writer.TryWrite(true);
        return api;
    }

    private async Task PumpAsync()
    {
        if (await _api.ConfigureAwait(false) is not { } api)
        {
            return;
        }

        await foreach (bool _ in _refresh.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            AudioOutput? now = api.DefaultOutput();
            bool moved = now != _default.Output;
            _default = new Holder(now);
            Interlocked.Exchange(ref _changed, NewSignal()).TrySetResult();
            try
            {
                OutputsChanged?.Invoke();
                if (moved)
                {
                    DefaultOutputChanged?.Invoke();
                }
            }
            catch (Exception e)
            {
                // One faulty handler must not stop later changes from being seen.
                _log.Write(LogLevel.Error, Area, "An output handler failed", e);
            }
        }
    }

    // Lets the struct be swapped in one step.
    private sealed record Holder(AudioOutput? Output);
}
