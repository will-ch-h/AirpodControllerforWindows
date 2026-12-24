using AirpodController.Contracts;

namespace AirpodController.App.Popup;

/// <summary>Decides when the connect message is due: once per connection, when AirPods are out of the case.</summary>
/// <remarks>Ported from main.cpp:912-930. Not safe for use from two threads at once.</remarks>
internal sealed class PopupPolicy(TimeProvider clock)
{
    /// <summary>Taking the AirPods out and in quickly makes new connections, but is one event to the wearer.</summary>
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(30);

    private bool _handled;
    private long? _last;

    public bool IsDue(PodState state)
    {
        if (state.Link != LinkState.Connected)
        {
            // Another attempt to connect says nothing about whether this one was announced.
            _handled &= state.Link == LinkState.Connecting;
            return false;
        }

        if (_handled || !HasBattery(state) || !IsOutOfCase(state))
        {
            return false;
        }

        _handled = true;
        bool quiet = _last is { } last && clock.GetElapsedTime(last) < Quiet;
        _last = clock.GetTimestamp();
        return !quiet;
    }

    private static bool HasBattery(PodState state) =>
        (state.Left.Percent ?? state.Right.Percent ?? state.Headset.Percent) is not null;

    private static bool IsOutOfCase(PodState state) =>
        PodFeatures.IsHeadset(state.Model)
        || state.LeftPlacement is PodPlacement.InEar or PodPlacement.OutOfEar
        || state.RightPlacement is PodPlacement.InEar or PodPlacement.OutOfEar;
}
