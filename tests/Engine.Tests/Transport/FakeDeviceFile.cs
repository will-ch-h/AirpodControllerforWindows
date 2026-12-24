using System.Collections.Concurrent;
using AirpodController.Engine.Transport;

namespace AirpodController.Engine.Tests.Transport;

/// <summary>Plays the driver. An operation finishes only when the test says so, even after a cancel or close.</summary>
internal sealed class FakeDeviceFile : IDeviceFile
{
    private readonly BlockingCollection<FakeIo> _reads = [];
    private readonly BlockingCollection<FakeIo> _writes = [];

    public ManualResetEventSlim CloseMayFinish { get; } = new(true);

    public ManualResetEventSlim Closed { get; } = new();

    public int WriteCount { get; private set; }

    public IPendingIo Read(byte[] buffer)
    {
        FakeIo io = new(buffer);
        _reads.Add(io);
        return io;
    }

    public IPendingIo Write(byte[] buffer)
    {
        WriteCount++;
        FakeIo io = new(buffer);
        _writes.Add(io);
        return io;
    }

    public void Close()
    {
        CloseMayFinish.Wait();
        Closed.Set();
    }

    public FakeIo NextRead() => Next(_reads);

    public FakeIo NextWrite() => Next(_writes);

    private static FakeIo Next(BlockingCollection<FakeIo> queue) =>
        queue.TryTake(out FakeIo? io, Wait.Limit) ? io : throw new TimeoutException("No operation was started.");
}

internal sealed class FakeIo(byte[] buffer) : IPendingIo
{
    private readonly TaskCompletionSource<IoResult> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public byte[] Buffer => buffer;

    public ManualResetEventSlim Cancelled { get; } = new();

    public Task<IoResult> Completion => _completion.Task;

    public void Cancel() => Cancelled.Set();

    /// <summary>What the driver does with a message: fill the buffer, then report the size.</summary>
    public void Deliver(ReadOnlySpan<byte> message)
    {
        message.CopyTo(buffer);
        Finish(0, (uint)message.Length);
    }

    public void Finish(uint error, uint bytes) => _completion.SetResult(new IoResult(error, bytes));
}

internal static class Wait
{
    /// <summary>Only reached when a test is failing.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    public static void Until(ManualResetEventSlim signal) =>
        Assert.IsTrue(signal.Wait(Limit), "Timed out waiting for the signal.");

    public static void Until(Func<bool> condition) =>
        Assert.IsTrue(SpinWait.SpinUntil(condition, Limit), "Timed out waiting for the condition.");
}
