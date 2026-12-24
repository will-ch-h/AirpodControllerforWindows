using AirpodController.Contracts;

namespace AirpodController.Platform.Audio;

/// <summary>Moves sound to the AirPods when they connect and lowers it while the wearer speaks.</summary>
public sealed class PodAudio : IAsyncDisposable
{
    private readonly IPodSession _session;
    private readonly ISettingsStore _settings;
    private readonly AudioEndpoints _endpoints;
    private readonly Ducker _ducker;
    private readonly Log _log;
    private readonly Lock _gate = new();
    private Guid? _connected;
    private CancellationTokenSource? _switching;

    public PodAudio(IPodSession session, ISettingsStore settings, TimeProvider clock, Log log)
    {
        _session = session;
        _settings = settings;
        _log = log;
        _endpoints = new AudioEndpoints(clock, log);
        _ducker = new Ducker(_endpoints, clock, log);
        session.StateChanged += OnState;
        session.SpeechChanged += OnSpeech;
        settings.Changed += OnSettings;
        _endpoints.DefaultOutputChanged += OnDefaultOutput;
        OnState(session.Current);
    }

    public IAudioEndpoints Endpoints => _endpoints;

    public async ValueTask DisposeAsync()
    {
        _session.StateChanged -= OnState;
        _session.SpeechChanged -= OnSpeech;
        _settings.Changed -= OnSettings;
        _endpoints.DefaultOutputChanged -= OnDefaultOutput;
        lock (_gate)
        {
            _switching?.Cancel();
        }

        await _ducker.DisposeAsync().ConfigureAwait(false);
        _endpoints.Dispose();
    }

    private void OnState(PodState state)
    {
        Guid? now = state.Link == LinkState.Connected ? state.ContainerId : null;
        CancellationToken ct;
        lock (_gate)
        {
            if (now == _connected)
            {
                return;
            }

            _connected = now;
            _switching?.Cancel();
            _switching = new CancellationTokenSource();
            ct = _switching.Token;
        }

        _ducker.Restore();
        if (now is { } device && _settings.Current.SwitchOutputOnConnect)
        {
            _ = SwitchAsync(device, ct);
        }
    }

    private async Task SwitchAsync(Guid device, CancellationToken ct)
    {
        try
        {
            await _endpoints.MakeDefaultOutputAsync(device, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // They disconnected first.
        }
        catch (Exception e)
        {
            _log.Write(LogLevel.Error, "audio", "Switching the output failed", e);
        }
    }

    private void OnSpeech(SpeechActivity activity)
    {
        if (activity == SpeechActivity.NotSpeaking)
        {
            _ducker.Release();
        }
        else if (_settings.Current.DuckOnSpeech && DefaultOutput() is { } output)
        {
            _ducker.Lower(output);
        }
    }

    private void OnSettings(AppSettings settings)
    {
        if (!settings.DuckOnSpeech)
        {
            _ducker.Restore();
        }
    }

    private void OnDefaultOutput()
    {
        if (DefaultOutput() is null)
        {
            _ducker.Restore();
        }
    }

    private string? DefaultOutput()
    {
        Guid? device;
        lock (_gate)
        {
            device = _connected;
        }

        return device is { } id ? _endpoints.FindDefaultOutput(id) : null;
    }
}
