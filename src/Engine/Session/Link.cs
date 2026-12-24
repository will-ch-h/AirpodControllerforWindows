using System.Diagnostics.CodeAnalysis;
using AirpodController.Engine.Transport;

namespace AirpodController.Engine.Session;

internal enum LinkStage { Opening, WaitingForHandshake, WaitingForFeatures, Live }

/// <summary>One connection attempt and everything that ends with it. Used only by the session's loop.</summary>
[SuppressMessage(
    "Reliability",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "Work that is still ending may use the token, and the source holds no native resource.")]
internal sealed class Link(PodDevice device)
{
    private readonly CancellationTokenSource _stop = new();
    private bool _wantsKeys;

    public PodDevice Device => device;

    /// <summary>Cancelled when the session lets go of this connection.</summary>
    public CancellationToken Stopped => _stop.Token;

    public PodStateBuilder State { get; } = new();

    public List<PendingCommand> Commands { get; } = [];

    /// <summary>Null until open. The task that opened the channel owns and disposes it.</summary>
    public IDriverChannel? Channel { get; set; }

    public LinkStage Stage { get; set; }

    public bool HasBattery { get; set; }

    /// <summary>Set once the need for new keys has been decided, so that they are requested at most once.</summary>
    public bool KeysChecked { get; set; }

    /// <summary>True from asking for keys until they arrive. Also read by the channel's thread.</summary>
    public bool WantsKeys
    {
        get => Volatile.Read(ref _wantsKeys);
        set => Volatile.Write(ref _wantsKeys, value);
    }

    public void Stop() => _stop.Cancel();
}
