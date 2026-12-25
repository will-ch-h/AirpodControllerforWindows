namespace AirpodController.Engine.Transport;

/// <summary>Knows whether Windows itself is connected to AirPods, without connecting to them.</summary>
public interface IPodConnections : IDisposable
{
    /// <summary>Raised on a background thread when the answer for a followed device may have changed.</summary>
    event Action<PodDevice>? Changed;

    /// <summary>Starts following a device and raises <see cref="Changed"/> once its state is known. Never throws.</summary>
    void Follow(PodDevice device);

    void Unfollow(PodDevice device);

    /// <summary>What Windows says now. False if it is not known.</summary>
    bool IsConnected(PodDevice device);
}
