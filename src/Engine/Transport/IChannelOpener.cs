namespace AirpodController.Engine.Transport;

public enum OpenStatus
{
    Opened,

    /// <summary>The device is no longer there.</summary>
    NotFound,

    /// <summary>Access was refused or another program holds the channel.</summary>
    InUse,

    /// <summary>The driver did not answer in time.</summary>
    TimedOut,

    /// <summary>Too many earlier opens or closes are still stuck in the driver, so this one was not tried.</summary>
    Stuck,

    Failed,
}

/// <param name="Status">Why there is or is not a channel.</param>
/// <param name="Channel">Set only when <see cref="OpenStatus.Opened"/>. The caller must dispose it.</param>
public readonly record struct OpenResult(OpenStatus Status, IDriverChannel? Channel);

public interface IChannelOpener
{
    /// <summary>Never blocks the caller. Throws only for cancellation.</summary>
    Task<OpenResult> OpenAsync(PodDevice device, CancellationToken ct);
}
