using AirpodController.Contracts;
using AirpodController.Protocol;

namespace AirpodController.Engine.Session;

/// <summary>Works out the state from one connection's messages. Make a new one for each connection.</summary>
/// <remarks>Ported from deviceinfo.hpp:128-137 and battery.hpp:72-155.</remarks>
internal sealed class PodStateBuilder
{
    // The ear message says primary and secondary; only a battery message says which side is primary.
    private BatteryPart? _primary;
    private EarMessage? _ear;

    public PodState Apply(PodState state, IPodMessage message) => message switch
    {
        BatteryMessage battery => Place(Apply(state, battery), battery.Primary ?? _primary, _ear),
        EarMessage ear => Place(state, _primary, ear),
        ModeMessage mode => state with { Mode = mode.Mode },
        AdaptiveLevelMessage level => state with { AdaptiveLevel = level.Level },
        ConversationAwarenessMessage awareness => state with { ConversationAwareness = awareness.Enabled },
        OneBudAncMessage oneBud => state with { OneBudAnc = oneBud.Enabled },
        MetadataMessage metadata => state with { Name = metadata.Name ?? state.Name, Model = metadata.Model },
        _ => state,
    };

    /// <summary>
    /// Adds what a broadcast tells: the model and battery levels. A level it leaves out keeps its last value.
    /// </summary>
    /// <remarks>Ported from battery.hpp:157-224 and main.cpp:900-908, without the ear state.</remarks>
    public static PodState Apply(PodState state, ProximityMessage message, BleBattery battery)
    {
        state = state with
        {
            Source = StateSource.BleBroadcast,
            Model = message.Model == PodModel.Unknown ? state.Model : message.Model,
        };
        if (state.Model is PodModel.AirPodsMaxLightning or PodModel.AirPodsMaxUsbC or PodModel.AirPodsMax2)
        {
            return state with { Headset = battery.Primary ?? battery.Secondary ?? battery.Case ?? state.Headset };
        }

        (BatteryLevel? left, BatteryLevel? right) =
            message.IsLeftPrimary ? (battery.Primary, battery.Secondary) : (battery.Secondary, battery.Primary);
        return state with
        {
            Left = left ?? state.Left,
            Right = right ?? state.Right,

            // A pod outside the case only repeats an old level.
            Case = (message.IsSenderInCase ? battery.Case : null) ?? state.Case,
        };
    }

    private static PodState Apply(PodState state, BatteryMessage battery) => state with
    {
        Left = Latest(battery.Left, state.Left),
        Right = Latest(battery.Right, state.Right),
        Case = Latest(battery.Case, state.Case),
        Headset = Latest(battery.Headset, state.Headset),
    };

    // A part that is out of reach, such as a closed case, keeps its last reading, as in the old app.
    private static BatteryLevel Latest(BatteryReading? reading, BatteryLevel last) =>
        reading is { Status: not BatteryStatus.Disconnected } known ? known.Level : last;

    private PodState Place(PodState state, BatteryPart? primary, EarMessage? ear)
    {
        _primary = primary;
        _ear = ear;

        // Placements stay unknown until both messages have arrived. AirPods Max have no left or right.
        return (primary, ear) switch
        {
            (BatteryPart.Left, not null) =>
                state with { LeftPlacement = ear.Primary, RightPlacement = ear.Secondary },
            (BatteryPart.Right, not null) =>
                state with { LeftPlacement = ear.Secondary, RightPlacement = ear.Primary },
            (BatteryPart.Headset, not null) =>
                state with { HeadsetPlacement = ear.Primary },
            _ => state,
        };
    }
}
