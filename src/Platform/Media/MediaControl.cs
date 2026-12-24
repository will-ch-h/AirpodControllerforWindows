using AirpodController.Contracts;
using Windows.Media.Control;
using Manager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace AirpodController.Platform.Media;

/// <summary>Pauses and resumes whatever app is playing, through the same controls as the media keys.</summary>
/// <remarks>
/// Ported from windowsaudiocontroller.cpp:441-520, which resumed whichever app was current by then. This remembers the
/// one it paused. Never log what is playing or in which app.
/// </remarks>
public sealed class MediaControl(TimeProvider clock, Log log) : IMediaControl
{
    private const string Area = "media";

    /// <summary>Another app answers these calls, and it may be hung.</summary>
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(3);

    private readonly Lock _gate = new();
    private Paused? _paused;

    public async Task<PauseToken?> PauseIfPlayingAsync(CancellationToken ct)
    {
        try
        {
            Manager manager = await Manager.RequestAsync().AsTask(ct).WaitAsync(AnswerTimeout, clock, ct)
                .ConfigureAwait(false);
            if (FindPlaying(manager) is not { } session)
            {
                return null;
            }

            // Watches before pausing, so nothing the user does afterwards is missed.
            Paused paused = new(session);
            if (!await session.TryPauseAsync().AsTask(ct).WaitAsync(AnswerTimeout, clock, ct).ConfigureAwait(false))
            {
                paused.Dispose();
                return null;
            }

            Replace(paused);
            return paused.Token;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            // The app can close at any moment, and each one fails in its own way.
            log.Write(LogLevel.Warning, Area, "Could not pause", e);
            return null;
        }
    }

    public async Task ResumeAsync(PauseToken token, CancellationToken ct)
    {
        Paused? paused;
        lock (_gate)
        {
            paused = _paused;
            if (paused?.Token != token)
            {
                return;
            }

            _paused = null;
        }

        using (paused)
        {
            try
            {
                // After a quick remove and reinsert the app may not have paused yet.
                await paused.Settled.WaitAsync(AnswerTimeout, clock, ct).ConfigureAwait(false);
                if (paused.IsUntouched)
                {
                    await paused.Session.TryPlayAsync().AsTask(ct).WaitAsync(AnswerTimeout, clock, ct)
                        .ConfigureAwait(false);
                }
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.Write(LogLevel.Warning, Area, "Could not resume", e);
            }
        }
    }

    // The one the media keys would control, or else any that is playing.
    private static Session? FindPlaying(Manager manager)
    {
        if (manager.GetCurrentSession() is { } current && StatusOf(current) == Status.Playing)
        {
            return current;
        }

        foreach (Session session in manager.GetSessions())
        {
            if (StatusOf(session) == Status.Playing)
            {
                return session;
            }
        }

        return null;
    }

    private static Status? StatusOf(Session session) => session.GetPlaybackInfo()?.PlaybackStatus;

    private void Replace(Paused paused)
    {
        Paused? old;
        lock (_gate)
        {
            old = _paused;
            _paused = paused;
        }

        old?.Dispose();
    }

    /// <summary>One app that we paused, watched for anything the user does to it.</summary>
    private sealed class Paused : IDisposable
    {
        private readonly TaskCompletionSource _settled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile bool _touched;

        public Paused(Session session)
        {
            Session = session;
            session.PlaybackInfoChanged += OnChanged;
        }

        public PauseToken Token { get; } = new(Guid.NewGuid());

        public Session Session { get; }

        /// <summary>Completes when the app reports that it has paused.</summary>
        public Task Settled
        {
            get
            {
                Check();
                return _settled.Task;
            }
        }

        public bool IsUntouched => !_touched && StatusOf(Session) == Status.Paused;

        public void Dispose() => Session.PlaybackInfoChanged -= OnChanged;

        private void OnChanged(Session sender, PlaybackInfoChangedEventArgs args)
        {
            try
            {
                Check();
            }
            catch (Exception)
            {
                // The app has gone, so there is nothing left to resume.
                _touched = true;
            }
        }

        private void Check()
        {
            Status? status = StatusOf(Session);
            if (status == Status.Paused)
            {
                _settled.TrySetResult();
            }
            else if (_settled.Task.IsCompleted)
            {
                // It paused and then changed again, and we did not do that.
                _touched = true;
            }
        }
    }
}
