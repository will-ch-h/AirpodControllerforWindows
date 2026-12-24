using System.Threading.Channels;
using AirpodController.Contracts;

namespace AirpodController.Platform.Media;

/// <summary>Pauses when AirPods leave the ears and resumes when they return.</summary>
/// <remarks>
/// Ported from mediacontroller.cpp:19-75. States are handled one at a time and in order, so a reinsert during a pause
/// waits for the pause to finish and then resumes.
/// </remarks>
public sealed class PausePolicy : IAsyncDisposable
{
    private readonly IPodSession _session;
    private readonly ISettingsStore _settings;
    private readonly IAudioEndpoints _endpoints;
    private readonly IMediaControl _media;
    private readonly Log _log;
    private readonly CancellationTokenSource _stop = new();
    private readonly Channel<PodState> _states =
        Channel.CreateUnbounded<PodState>(new UnboundedChannelOptions { SingleReader = true });

    private readonly Task _pump;

    // Below here: used only by the pump.
    private int? _worn;
    private PauseToken? _paused;

    public PausePolicy(
        IPodSession session, ISettingsStore settings, IAudioEndpoints endpoints, IMediaControl media, Log log)
    {
        _session = session;
        _settings = settings;
        _endpoints = endpoints;
        _media = media;
        _log = log;
        _pump = Task.Run(PumpAsync);
        session.StateChanged += OnState;
        OnState(session.Current);
    }

    public async ValueTask DisposeAsync()
    {
        _session.StateChanged -= OnState;
        _states.Writer.TryComplete();
        await _stop.CancelAsync().ConfigureAwait(false);
        await _pump.ConfigureAwait(false);
        _stop.Dispose();
    }

    /// <summary>How many are in an ear, or null until both sides are known.</summary>
    private static int? CountWorn(PodState state)
    {
        // A headset covers both ears, so taking it off counts as removing both.
        (PodPlacement left, PodPlacement right) = state.HeadsetPlacement == PodPlacement.Unknown
            ? (state.LeftPlacement, state.RightPlacement)
            : (state.HeadsetPlacement, state.HeadsetPlacement);
        return left == PodPlacement.Unknown || right == PodPlacement.Unknown
            ? null
            : (left == PodPlacement.InEar ? 1 : 0) + (right == PodPlacement.InEar ? 1 : 0);
    }

    private void OnState(PodState state) => _states.Writer.TryWrite(state);

    private async Task PumpAsync()
    {
        try
        {
            await foreach (PodState state in _states.Reader.ReadAllAsync(_stop.Token).ConfigureAwait(false))
            {
                try
                {
                    await HandleAsync(state).ConfigureAwait(false);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    _log.Write(LogLevel.Error, "media", "Handling a state failed", e);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Disposed.
        }
    }

    private async Task HandleAsync(PodState state)
    {
        int? before = _worn;
        int? now = state.Link == LinkState.Connected ? CountWorn(state) : null;
        _worn = now;
        if (now is not { } worn)
        {
            // Resuming hours later, on the next connection, would be a surprise.
            _paused = null;
            return;
        }

        if (before is not { } was || worn == was || state.ContainerId is not { } device)
        {
            return;
        }

        AppSettings settings = _settings.Current;
        int needed = settings.Pause switch
        {
            PauseBehavior.WhenOneRemoved => 2,
            PauseBehavior.WhenBothRemoved => 1,
            _ => 0,
        };
        if (!_endpoints.IsDefaultOutput(device))
        {
            return;
        }

        if (worn < was && worn < needed)
        {
            _paused = await _media.PauseIfPlayingAsync(_stop.Token).ConfigureAwait(false) ?? _paused;
        }
        else if (worn > was && worn >= needed && _paused is { } paused)
        {
            _paused = null;
            if (settings.ResumeOnInsert && needed > 0)
            {
                await _media.ResumeAsync(paused, _stop.Token).ConfigureAwait(false);
            }
        }
    }
}
