using System.Collections.Concurrent;
using AirpodController.Contracts;
using AirpodController.Contracts.Testing;
using AirpodController.Engine.Transport;

namespace AirpodController.Engine.Tests.Transport;

[TestClass]
public sealed class DriverChannelTests : IAsyncDisposable
{
    private const uint DeviceGone = Win32Error.DeviceNotConnected;

    private static readonly byte[] Message = [0x04, 0x00, 0x04, 0x00, 0x31];

    private readonly ManualClock _clock = new();
    private readonly FakeDeviceFile _file = new();
    private readonly DriverChannel _channel;

    public DriverChannelTests() => _channel = new DriverChannel(_file, _clock, Log.None);

    public ValueTask DisposeAsync() => _channel.DisposeAsync();

    [TestMethod]
    public async Task Each_read_is_one_message_and_is_erased_after_handling()
    {
        BlockingCollection<string> received = [];
        Task<ChannelEnd> receive = _channel.ReceiveAsync(m => received.Add(Convert.ToHexString(m)), default);

        FakeIo first = _file.NextRead();
        Assert.HasCount(DriverChannel.BufferSize, first.Buffer);
        first.Buffer[900] = 0xAA; // more than the driver reports
        first.Deliver([1, 2, 3]);

        FakeIo second = _file.NextRead();
        Assert.IsTrue(IsErased(second.Buffer));
        second.Deliver([4]);
        _file.NextRead().Finish(DeviceGone, 0);

        Assert.AreEqual(ChannelEnd.DeviceGone, await receive.WaitAsync(Wait.Limit));
        Assert.AreEqual("010203 04", string.Join(' ', received));
    }

    [TestMethod]
    public async Task Buffer_is_erased_when_the_handler_throws()
    {
        Task<ChannelEnd> receive = _channel.ReceiveAsync(_ => throw new FormatException(), default);
        FakeIo read = _file.NextRead();
        read.Deliver(Message);

        await Assert.ThrowsExactlyAsync<FormatException>(() => receive.WaitAsync(Wait.Limit));
        Assert.IsTrue(IsErased(read.Buffer));
    }

    [TestMethod]
    [DataRow(0u, 1025u, ChannelEnd.Fault)]
    [DataRow(0u, uint.MaxValue, ChannelEnd.Fault)]
    [DataRow(Win32Error.MoreData, 1024u, ChannelEnd.Fault)]
    [DataRow(Win32Error.InsufficientBuffer, 0u, ChannelEnd.Fault)]
    [DataRow(DeviceGone, 5u, ChannelEnd.DeviceGone)]
    [DataRow(Win32Error.OperationAborted, 0u, ChannelEnd.DeviceGone)]
    public async Task Bad_reads_end_the_channel_without_a_message(uint error, uint bytes, ChannelEnd expected)
    {
        int messages = 0;
        Task<ChannelEnd> receive = _channel.ReceiveAsync(_ => messages++, default);
        _file.NextRead().Finish(error, bytes);

        Assert.AreEqual(expected, await receive.WaitAsync(Wait.Limit));
        Assert.AreEqual(0, messages);
    }

    [TestMethod]
    public async Task A_full_buffer_is_accepted()
    {
        int length = 0;
        Task<ChannelEnd> receive = _channel.ReceiveAsync(m => length = m.Length, default);
        _file.NextRead().Deliver(new byte[DriverChannel.BufferSize]);
        _file.NextRead().Finish(DeviceGone, 0);

        await receive.WaitAsync(Wait.Limit);
        Assert.AreEqual(DriverChannel.BufferSize, length);
    }

    [TestMethod]
    public async Task Empty_reads_are_skipped_but_cannot_spin_forever()
    {
        int messages = 0;
        Task<ChannelEnd> receive = _channel.ReceiveAsync(_ => messages++, default);
        _file.NextRead().Finish(0, 0);
        _file.NextRead().Deliver(Message);
        for (int i = 0; i < DriverChannel.MaxEmptyReads; i++)
        {
            _file.NextRead().Finish(0, 0);
        }

        Assert.AreEqual(ChannelEnd.Fault, await receive.WaitAsync(Wait.Limit));
        Assert.AreEqual(1, messages);
    }

    [TestMethod]
    public async Task Cancelled_receive_returns_at_once_and_erases_late_data()
    {
        int messages = 0;
        using CancellationTokenSource cancel = new();
        Task<ChannelEnd> receive = _channel.ReceiveAsync(_ => messages++, cancel.Token);
        FakeIo read = _file.NextRead();
        await cancel.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => receive.WaitAsync(Wait.Limit));
        Wait.Until(read.Cancelled);

        // The driver lost the race with the cancel and still fills the buffer.
        read.Deliver(Message);
        Wait.Until(() => IsErased(read.Buffer));
        Assert.AreEqual(0, messages);
    }

    [TestMethod]
    public void Receiving_twice_is_misuse()
    {
        _ = _channel.ReceiveAsync(_ => { }, default);
        Assert.ThrowsExactly<InvalidOperationException>(() => { _ = _channel.ReceiveAsync(_ => { }, default); });
    }

    [TestMethod]
    public async Task Write_sends_a_copy_and_erases_it()
    {
        Task<WriteResult> write = _channel.WriteAsync(Message, default);
        FakeIo io = _file.NextWrite();
        CollectionAssert.AreEqual(Message, io.Buffer);
        Assert.AreNotSame(Message, io.Buffer);
        io.Finish(0, (uint)Message.Length);

        Assert.AreEqual(WriteResult.Sent, await write.WaitAsync(Wait.Limit));
        Wait.Until(() => IsErased(io.Buffer));
    }

    [TestMethod]
    [DataRow(0u, 4u)]
    [DataRow(0u, 6u)]
    [DataRow(DeviceGone, 0u)]
    public async Task Partial_and_failed_writes_are_failures(uint error, uint bytes)
    {
        Task<WriteResult> write = _channel.WriteAsync(Message, default);
        _file.NextWrite().Finish(error, bytes);
        Assert.AreEqual(WriteResult.Failed, await write.WaitAsync(Wait.Limit));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1025)]
    public async Task Writes_of_an_impossible_size_are_misuse(int length)
    {
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => _channel.WriteAsync(new byte[length], default));
        Assert.AreEqual(0, _file.WriteCount);
    }

    [TestMethod]
    public async Task Timed_out_write_leaves_the_buffer_alone_until_the_driver_finishes()
    {
        Task<WriteResult> write = _channel.WriteAsync(Message, default);
        FakeIo io = _file.NextWrite();
        _clock.Advance(DriverChannel.WriteTimeout - TimeSpan.FromTicks(1));
        Assert.IsFalse(write.IsCompleted);
        _clock.Advance(TimeSpan.FromTicks(1));

        Assert.AreEqual(WriteResult.TimedOut, await write.WaitAsync(Wait.Limit));
        Assert.IsTrue(io.Cancelled.IsSet);
        CollectionAssert.AreEqual(Message, io.Buffer);

        // The next write waits its turn, so an unresponsive driver never holds more than one buffer.
        Task<WriteResult> next = _channel.WriteAsync(new byte[] { 9 }, default);
        Assert.AreEqual(1, _file.WriteCount);

        io.Finish(Win32Error.OperationAborted, 0);
        FakeIo nextIo = _file.NextWrite();
        Assert.IsTrue(IsErased(io.Buffer));
        nextIo.Finish(0, 1);
        Assert.AreEqual(WriteResult.Sent, await next.WaitAsync(Wait.Limit));
        Assert.IsFalse(nextIo.Cancelled.IsSet);
    }

    [TestMethod]
    public async Task Queued_write_times_out_without_being_sent()
    {
        Task<WriteResult> stuck = _channel.WriteAsync(Message, default);
        Task<WriteResult> queued = _channel.WriteAsync(Message, default);
        _clock.Advance(DriverChannel.WriteTimeout);

        Assert.AreEqual(WriteResult.TimedOut, await stuck.WaitAsync(Wait.Limit));
        Assert.AreEqual(WriteResult.TimedOut, await queued.WaitAsync(Wait.Limit));
        Assert.AreEqual(1, _file.WriteCount);
    }

    [TestMethod]
    public async Task Cancelled_write_throws_at_once_and_keeps_the_buffer()
    {
        using CancellationTokenSource cancel = new();
        Task<WriteResult> write = _channel.WriteAsync(Message, cancel.Token);
        FakeIo io = _file.NextWrite();
        await cancel.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => write.WaitAsync(Wait.Limit));
        Assert.IsTrue(io.Cancelled.IsSet);
        CollectionAssert.AreEqual(Message, io.Buffer);
        io.Finish(Win32Error.OperationAborted, 0);
        Wait.Until(() => IsErased(io.Buffer));
    }

    [TestMethod]
    public async Task Removal_mid_read_and_mid_write_reported_by_the_driver_ends_both()
    {
        Task<ChannelEnd> receive = _channel.ReceiveAsync(_ => { }, default);
        Task<WriteResult> write = _channel.WriteAsync(Message, default);
        _file.NextRead().Finish(DeviceGone, 0);
        _file.NextWrite().Finish(DeviceGone, 0);

        Assert.AreEqual(ChannelEnd.DeviceGone, await receive.WaitAsync(Wait.Limit));
        Assert.AreEqual(WriteResult.Failed, await write.WaitAsync(Wait.Limit));
    }

    [TestMethod]
    public async Task Removal_the_driver_never_reports_still_ends_both_when_disposed()
    {
        int messages = 0;
        Task<ChannelEnd> receive = _channel.ReceiveAsync(_ => messages++, default);
        Task<WriteResult> write = _channel.WriteAsync(Message, default);
        FakeIo read = _file.NextRead();
        FakeIo io = _file.NextWrite();
        await _channel.DisposeAsync().AsTask().WaitAsync(Wait.Limit);

        Assert.AreEqual(ChannelEnd.Closed, await receive.WaitAsync(Wait.Limit));
        Assert.AreEqual(WriteResult.Failed, await write.WaitAsync(Wait.Limit));
        CollectionAssert.AreEqual(Message, io.Buffer);

        read.Deliver(Message);
        io.Finish(Win32Error.OperationAborted, 0);
        Wait.Until(() => IsErased(read.Buffer) && IsErased(io.Buffer));
        Assert.AreEqual(0, messages);
    }

    [TestMethod]
    public async Task Writing_after_dispose_fails_without_touching_the_driver()
    {
        await _channel.DisposeAsync().AsTask().WaitAsync(Wait.Limit);
        Assert.AreEqual(WriteResult.Failed, await _channel.WriteAsync(Message, default));
        Assert.AreEqual(0, _file.WriteCount);
    }

    [TestMethod]
    public async Task Hung_close_does_not_hold_up_dispose()
    {
        _file.CloseMayFinish.Reset();
        Task dispose = _channel.DisposeAsync().AsTask();
        Assert.IsFalse(dispose.IsCompleted);
        _clock.Advance(DriverChannel.CloseTimeout);
        await dispose.WaitAsync(Wait.Limit);
        Assert.IsFalse(_file.Closed.IsSet);

        _file.CloseMayFinish.Set();
        Wait.Until(_file.Closed);
        await _channel.DisposeAsync().AsTask().WaitAsync(Wait.Limit);
    }

    private static bool IsErased(byte[] buffer) => !buffer.AsSpan().ContainsAnyExcept((byte)0);
}
