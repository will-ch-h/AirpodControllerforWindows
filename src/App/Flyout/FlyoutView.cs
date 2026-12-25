using System.Globalization;
using AirpodController.Contracts;

namespace AirpodController.App.Flyout;

internal enum BatteryBand { Unknown, Low, Medium, High }

/// <summary>One battery ring. Ported from PodColumn.qml and BatteryIndicator.qml:35-41.</summary>
/// <param name="Name">Read by Narrator, for example "Left".</param>
/// <param name="Prefix">Shown before the level when two pods have their own ring: "L" or "R".</param>
/// <param name="Level">The battery.</param>
internal sealed record BatteryItem(string Name, string? Prefix, BatteryLevel Level)
{
    public string Text
    {
        get
        {
            string level = Level.Percent is { } p ? string.Create(CultureInfo.CurrentCulture, $"{p}%") : "--";
            return Prefix is null ? level : $"{Prefix} {level}";
        }
    }

    public BatteryBand Band => Level switch
    {
        { Percent: null } => BatteryBand.Unknown,
        { Charging: true } => BatteryBand.High,
        { Percent: <= 20 } => BatteryBand.Low,
        { Percent: <= 50 } => BatteryBand.Medium,
        _ => BatteryBand.High,
    };

    public string Spoken => Name
        + (Level.Percent is { } p ? string.Create(CultureInfo.CurrentCulture, $", battery {p}%") : ", battery unknown")
        + (Level.Charging ? ", charging" : "");
}

/// <summary>The pictures and the rings under them.</summary>
internal sealed record DeviceView
{
    /// <summary>File names in Assets, chosen only from our own list and never from device data.</summary>
    public required PodImages Images { get; init; }

    public bool IsHeadset { get; init; }

    /// <summary>Both pods when their levels are close, otherwise the left one. The headset for AirPods Max.</summary>
    public required BatteryItem First { get; init; }

    /// <summary>The right pod, when it needs its own ring.</summary>
    public BatteryItem? Second { get; init; }

    /// <summary>Null for AirPods Max, whose case has no battery.</summary>
    public BatteryItem? Case { get; init; }

    /// <summary>A pod that is out of the ear is dimmed, as in the old app.</summary>
    public bool IsLeftDimmed { get; init; }

    public bool IsRightDimmed { get; init; }

    /// <summary>What Narrator says about the picture, for example "Left in ear, right in case".</summary>
    public required string Placement { get; init; }
}

/// <summary>Everything the flyout shows, already decided, so the window only copies values into controls.</summary>
internal sealed record FlyoutView
{
    public required string Title { get; init; }
    public required string Status { get; init; }

    /// <summary>Null when no battery has ever been seen.</summary>
    public DeviceView? Device { get; init; }

    /// <summary>Empty when there is no control channel.</summary>
    public required IReadOnlyList<ListeningMode> Modes { get; init; }

    public ListeningMode SelectedMode { get; init; }

    /// <summary>Null hides the slider.</summary>
    public int? AdaptiveLevel { get; init; }

    /// <summary>Null hides the switch.</summary>
    public bool? ConversationAwareness { get; init; }

    /// <summary>Shows the button that connects, even if another device uses the AirPods.</summary>
    public bool CanConnect { get; init; }

    /// <summary>A command is waiting for the AirPods, or they are connecting.</summary>
    public bool IsBusy { get; init; }

    public string? Problem { get; init; }

    /// <summary>False while the cause is still there.</summary>
    public bool CanDismissProblem { get; init; }
}
