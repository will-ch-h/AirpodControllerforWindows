using System.Globalization;
using AirpodController.Contracts;

namespace AirpodController.App.Flyout;

internal enum BatteryBand { Unknown, Low, Medium, High }

/// <summary>One battery ring. Ported from PodColumn.qml and BatteryIndicator.qml:35-41.</summary>
internal sealed record BatteryItem(string Label, BatteryLevel Level, PodPlacement Placement)
{
    public string Text => Level.Percent is { } p ? string.Create(CultureInfo.CurrentCulture, $"{p}%") : "--";

    public string Detail => Placement switch
    {
        PodPlacement.InEar => "In ear",
        PodPlacement.OutOfEar => "Out of ear",
        PodPlacement.InCase => "In case",
        _ => Level.Charging ? "Charging" : "",
    };

    public bool IsDimmed => Placement is PodPlacement.OutOfEar or PodPlacement.InCase;

    public BatteryBand Band => Level switch
    {
        { Percent: null } => BatteryBand.Unknown,
        { Charging: true } => BatteryBand.High,
        { Percent: <= 20 } => BatteryBand.Low,
        { Percent: <= 50 } => BatteryBand.Medium,
        _ => BatteryBand.High,
    };

    /// <summary>What Narrator reads.</summary>
    public string Spoken
    {
        get
        {
            string text = $"{Label}, {(Level.Percent is null ? "battery unknown" : $"battery {Text}")}";
            if (Level.Charging)
            {
                text += ", charging";
            }

            return Placement == PodPlacement.Unknown ? text : $"{text}, {Detail}";
        }
    }
}

/// <summary>Everything the flyout shows, already decided, so the window only copies values into controls.</summary>
internal sealed record FlyoutView
{
    public required string Title { get; init; }
    public required string Status { get; init; }
    public required IReadOnlyList<BatteryItem> Batteries { get; init; }

    /// <summary>Empty when there is no control channel.</summary>
    public required IReadOnlyList<ListeningMode> Modes { get; init; }

    public ListeningMode SelectedMode { get; init; }

    /// <summary>Null hides the slider.</summary>
    public int? AdaptiveLevel { get; init; }

    /// <summary>Null hides the switch.</summary>
    public bool? ConversationAwareness { get; init; }

    /// <summary>A command is waiting for the AirPods, or they are connecting.</summary>
    public bool IsBusy { get; init; }

    public string? Problem { get; init; }

    /// <summary>False while the cause is still there.</summary>
    public bool CanDismissProblem { get; init; }
}
