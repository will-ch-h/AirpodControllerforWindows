namespace AirpodController.Contracts;

public enum CommandResult
{
    /// <summary>The AirPods echoed the new value.</summary>
    Confirmed,

    /// <summary>Sent, but this command has no echo.</summary>
    SentUnconfirmed,

    NotConnected,

    /// <summary>The value is invalid or this model does not support it. Nothing was sent.</summary>
    Rejected,

    TimedOut,
}

/// <summary>
/// The connection to one set of AirPods. Implemented by Engine, used by App.
/// </summary>
/// <remarks>
/// Commands never change <see cref="Current"/> optimistically: it changes only when the AirPods report a value.
/// Commands report failure through <see cref="CommandResult"/> and throw only for cancellation or use after dispose.
/// </remarks>
public interface IPodSession : IAsyncDisposable
{
    /// <summary>Never null; safe to read from any thread.</summary>
    PodState Current { get; }

    /// <summary>Raised in order, only when something changed, and never on the UI thread.</summary>
    event Action<PodState> StateChanged;

    /// <summary>
    /// Raised never on the UI thread. If the link drops mid-speech, NotSpeaking is raised after the state change.
    /// </summary>
    event Action<SpeechActivity> SpeechChanged;

    Task StartAsync(CancellationToken ct);

    /// <summary>
    /// Connects now, even if that takes the AirPods from another device. Confirmed once connected; TimedOut or
    /// NotConnected if it did not work.
    /// </summary>
    Task<CommandResult> ConnectAsync(CancellationToken ct);

    Task<CommandResult> SetModeAsync(ListeningMode mode, CancellationToken ct);

    /// <param name="level">0 to 100.</param>
    /// <param name="ct">Cancels waiting; the command may already have been sent.</param>
    Task<CommandResult> SetAdaptiveLevelAsync(int level, CancellationToken ct);

    Task<CommandResult> SetConversationAwarenessAsync(bool enabled, CancellationToken ct);

    Task<CommandResult> SetOneBudAncAsync(bool enabled, CancellationToken ct);

    /// <summary>
    /// Has no echo, so success is SentUnconfirmed. <see cref="PodState.Name"/> changes when the AirPods next
    /// report it, usually on the next connection.
    /// </summary>
    Task<CommandResult> RenameAsync(string name, CancellationToken ct);

    void NotifySuspending();

    void NotifyResumed();
}
