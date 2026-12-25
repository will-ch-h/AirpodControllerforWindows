using System.Globalization;

namespace AirpodController.Contracts;

public enum LinkState { NoDriver, Disconnected, Connecting, Connected }

public enum ListeningMode { Unknown, Off, NoiseCancellation, Transparency, Adaptive }

public enum PodPlacement { Unknown, InEar, OutOfEar, InCase }

public enum StateSource { None, ControlChannel, BleBroadcast }

public enum SpeechActivity { NotSpeaking, Speaking }

// Ported from enums.h:27-40.
public enum PodModel
{
    Unknown,
    AirPods1,
    AirPods2,
    AirPods3,
    AirPods4,
    AirPods4Anc,

    /// <summary>With either case; they do the same things.</summary>
    AirPods5,
    AirPodsPro,
    AirPodsPro2Lightning,
    AirPodsPro2UsbC,
    AirPodsPro3,
    AirPodsMaxLightning,
    AirPodsMaxUsbC,
    AirPodsMax2,
}

/// <param name="Percent">0 to 100, or null when unknown. Never use 0 to mean unknown.</param>
public readonly record struct BatteryLevel(int? Percent, bool Charging);

/// <summary>An immutable snapshot of everything known about the AirPods.</summary>
public sealed record PodState
{
    public static PodState Empty { get; } = new() { Link = LinkState.Disconnected, Source = StateSource.None };

    public required LinkState Link { get; init; }
    public required StateSource Source { get; init; }

    /// <summary>True while the AirPods are nearby but connected to something other than this PC.</summary>
    public bool UsedElsewhere { get; init; }

    /// <summary>Links the pods to their audio endpoint. Can be derived from the address, so never log it.</summary>
    public Guid? ContainerId { get; init; }

    /// <summary>Set by the remote device: treat as untrusted text.</summary>
    public string? Name { get; init; }

    public PodModel Model { get; init; }
    public BatteryLevel Left { get; init; }
    public BatteryLevel Right { get; init; }
    public BatteryLevel Case { get; init; }

    /// <summary>AirPods Max only; the other three are unknown for that model.</summary>
    public BatteryLevel Headset { get; init; }

    public PodPlacement LeftPlacement { get; init; }
    public PodPlacement RightPlacement { get; init; }

    /// <summary>AirPods Max only: InEar means worn. The other two stay unknown for that model.</summary>
    public PodPlacement HeadsetPlacement { get; init; }

    public ListeningMode Mode { get; init; }

    /// <summary>0 to 100, or null when unknown.</summary>
    public int? AdaptiveLevel { get; init; }

    public bool? ConversationAwareness { get; init; }
    public bool? OneBudAnc { get; init; }

    /// <summary>
    /// The state after the link drops: <see cref="Name"/> and <see cref="Model"/> stay, everything live resets.
    /// </summary>
    public PodState AfterLinkLost(LinkState link) => new()
    {
        Link = link,
        Source = StateSource.None,
        Name = Name,
        Model = Model,
    };

    /// <summary>
    /// Leaves out <see cref="Name"/> and <see cref="ContainerId"/>, so a state that reaches a log identifies nobody.
    /// </summary>
    public override string ToString() =>
        $"{nameof(PodState)} {{ {Link}, {Source}, used elsewhere {UsedElsewhere}, {Model}, left {Text(Left)} {LeftPlacement}, "
        + $"right {Text(Right)} {RightPlacement}, case {Text(Case)}, headset {Text(Headset)} {HeadsetPlacement}, mode {Mode}, "
        + $"adaptive {AdaptiveLevel?.ToString(CultureInfo.InvariantCulture) ?? "?"}, "
        + $"awareness {ConversationAwareness?.ToString() ?? "?"}, one bud {OneBudAnc?.ToString() ?? "?"} }}";

    private static string Text(BatteryLevel level) =>
        (level.Percent?.ToString(CultureInfo.InvariantCulture) ?? "?") + (level.Charging ? "+" : "");
}
