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

    public PodDevice Device => device;

    /// <summary>Cancelled when the session lets go of this connection.</summary>
    public CancellationToken Stopped => _stop.Token;

    public PodStateBuilder State { get; } = new();

    public List<PendingCommand> Commands { get; } = [];

    /// <summary>Null until open. The task that opened the channel owns and disposes it.</summary>
    public IDriverChannel? Channel { get; set; }

    public LinkStage Stage { get; set; }

    public bool HasBattery { get; set; }

    public void Stop() => _stop.Cancel();
}
