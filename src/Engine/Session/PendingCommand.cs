using AirpodController.Contracts;
using AirpodController.Protocol;

namespace AirpodController.Engine.Session;

/// <summary>A command whose caller is waiting for a result.</summary>
/// <param name="packet">The message to send.</param>
/// <param name="echo">What the AirPods report once they accept it, or null if they report nothing.</param>
internal sealed class PendingCommand(byte[] packet, IPodMessage? echo)
{
    private readonly TaskCompletionSource<CommandResult> _result =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public byte[] Packet => packet;

    public IPodMessage? Echo => echo;

    /// <summary>False once there is a result or the caller has cancelled.</summary>
    public bool IsWaiting => !_result.Task.IsCompleted;

    /// <summary>The first result wins; later ones are ignored.</summary>
    public void Finish(CommandResult result) => _result.TrySetResult(result);

    public async Task<CommandResult> WaitAsync(CancellationToken ct)
    {
        using CancellationTokenRegistration onCancel = ct.Register(() => _result.TrySetCanceled(ct));
        return await _result.Task.ConfigureAwait(false);
    }
}
