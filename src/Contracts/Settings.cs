namespace AirpodController.Contracts;

public enum PauseBehavior { WhenOneRemoved, WhenBothRemoved, Never }

public sealed record AppSettings(
    PauseBehavior Pause = PauseBehavior.WhenOneRemoved,
    bool ResumeOnInsert = true,
    bool SwitchOutputOnConnect = true,
    bool DuckOnSpeech = true,
    bool ShowConnectPopup = true,
    bool StartWithWindows = false);

/// <summary>Implemented by Platform.</summary>
public interface ISettingsStore
{
    /// <summary>Never null; safe to read from any thread. Defaults if the file is missing or corrupt.</summary>
    AppSettings Current { get; }

    Task SaveAsync(AppSettings settings, CancellationToken ct);

    /// <summary>May be raised off the UI thread.</summary>
    event Action<AppSettings> Changed;
}
