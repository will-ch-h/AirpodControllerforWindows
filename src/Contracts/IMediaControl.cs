namespace AirpodController.Contracts;

/// <summary>Opaque proof that we paused something. Only the <see cref="IMediaControl"/> that made it understands it.</summary>
public sealed record PauseToken(Guid Id);

/// <summary>Implemented by Platform.</summary>
public interface IMediaControl
{
    /// <summary>Null if nothing was playing.</summary>
    Task<PauseToken?> PauseIfPlayingAsync(CancellationToken ct);

    /// <summary>Resumes only what we paused, and does nothing if the user has touched it since.</summary>
    Task ResumeAsync(PauseToken token, CancellationToken ct);
}
