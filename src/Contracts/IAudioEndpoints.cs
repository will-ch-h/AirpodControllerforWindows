namespace AirpodController.Contracts;

/// <summary>Audio outputs, matched by device container id and never by name. Implemented by Platform.</summary>
public interface IAudioEndpoints
{
    bool IsDefaultOutput(Guid containerId);

    /// <summary>Waits for the endpoint to appear if needed. False if it never did or Windows refused.</summary>
    Task<bool> MakeDefaultOutputAsync(Guid containerId, CancellationToken ct);

    /// <summary>Raised off the UI thread.</summary>
    event Action DefaultOutputChanged;
}
