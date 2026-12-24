using System.Collections.Concurrent;
using AirpodController.Contracts;
using AirpodController.Contracts.Testing;
using AirpodController.Engine.Transport;

namespace AirpodController.Engine.Tests.Transport;

[TestClass]
public sealed class ChannelOpenerTests
{
    private static readonly PodDevice Device = new(@"\\?\test", null);

    private readonly ManualClock _clock = new();
    private readonly HeldOpener _files = new();
    private readonly ChannelOpener _opener;

    public ChannelOpenerTests() => _opener = new ChannelOpener(_files, _clock, Log.None);

    [TestMethod]
    public async Task Open_returns_at_once_and_yields_a_working_channel()
    {
        Task<OpenResult> open = _opener.OpenAsync(Device, default);
        OpenCall call = _files.Next();
        Assert.IsFalse(open.IsCompleted);
        Assert.AreEqual(Device.Path, call.Path);

        FakeDeviceFile file = new();
        call.Succeed(file);
        OpenResult result = await open.WaitAsync(Wait.Limit);
        Assert.AreEqual(OpenStatus.Opened, result.Status);
        await using IDriverChannel channel = result.Channel!;

        Task<WriteResult> write = channel.WriteAsync(new byte[] { 1 }, default);
        file.NextWrite().Finish(0, 1);
        Assert.AreEqual(WriteResult.Sent, await write.WaitAsync(Wait.Limit));
    }

    [TestMethod]
    [DataRow(Win32Error.FileNotFound, OpenStatus.NotFound)]
    [DataRow(Win32Error.DeviceNotConnected, OpenStatus.NotFound)]
    [DataRow(Win32Error.AccessDenied, OpenStatus.InUse)]
    [DataRow(Win32Error.SharingViolation, OpenStatus.InUse)]
    [DataRow(31u, OpenStatus.Failed)]
    public async Task Errors_become_a_status(uint error, OpenStatus expected)
    {
        Task<OpenResult> open = _opener.OpenAsync(Device, default);
        _files.Next().Fail(error);
        OpenResult result = await open.WaitAsync(Wait.Limit);
        Assert.AreEqual(expected, result.Status);
        Assert.IsNull(result.Channel);
    }

    [TestMethod]
    public async Task Hung_open_times_out_and_a_late_handle_is_closed()
    {
        Task<OpenResult> open = _opener.OpenAsync(Device, default);
        OpenCall call = _files.Next();
        _clock.Advance(ChannelOpener.OpenTimeout);
        Assert.AreEqual(OpenStatus.TimedOut, (await open.WaitAsync(Wait.Limit)).Status);

        FakeDeviceFile late = new();
        call.Succeed(late);
        Wait.Until(late.Closed);
    }

    [TestMethod]
    public async Task Cancelled_open_throws_and_a_late_handle_is_closed()
    {
        using CancellationTokenSource cancel = new();
        Task<OpenResult> open = _opener.OpenAsync(Device, cancel.Token);
        OpenCall call = _files.Next();
        await cancel.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => open.WaitAsync(Wait.Limit));

        FakeDeviceFile late = new();
        call.Succeed(late);
        Wait.Until(late.Closed);
    }

    [TestMethod]
    public async Task Stuck_opens_are_limited_and_recover()
    {
        List<OpenCall> calls = [];
        for (int i = 0; i < ChannelOpener.MaxHandles; i++)
        {
            Task<OpenResult> open = _opener.OpenAsync(Device, default);
            calls.Add(_files.Next());
            _clock.Advance(ChannelOpener.OpenTimeout);
            Assert.AreEqual(OpenStatus.TimedOut, (await open.WaitAsync(Wait.Limit)).Status);
        }

        Assert.AreEqual(OpenStatus.Stuck, (await _opener.OpenAsync(Device, default)).Status);

        calls[0].Fail(Win32Error.DeviceNotConnected);
        await AssertCanOpenAsync();
        calls.ForEach(c => c.Fail(Win32Error.DeviceNotConnected));
    }

    [TestMethod]
    public async Task Stuck_closes_count_towards_the_limit()
    {
        List<FakeDeviceFile> files = [];
        for (int i = 0; i < ChannelOpener.MaxHandles; i++)
        {
            FakeDeviceFile file = new();
            file.CloseMayFinish.Reset();
            files.Add(file);
            Task<OpenResult> open = _opener.OpenAsync(Device, default);
            _files.Next().Succeed(file);
            Task dispose = (await open.WaitAsync(Wait.Limit)).Channel!.DisposeAsync().AsTask();
            _clock.Advance(DriverChannel.CloseTimeout);
            await dispose.WaitAsync(Wait.Limit);
        }

        Assert.AreEqual(OpenStatus.Stuck, (await _opener.OpenAsync(Device, default)).Status);

        files.ForEach(f => f.CloseMayFinish.Set());
        await AssertCanOpenAsync();
    }

    [TestMethod]
    public async Task Racing_timeouts_never_leak_a_handle()
    {
        for (int i = 0; i < 500; i++)
        {
            Task<OpenResult> open = _opener.OpenAsync(Device, default);
            OpenCall call = _files.Next();
            FakeDeviceFile file = new();
            Task expire = Task.Run(() => _clock.Advance(ChannelOpener.OpenTimeout));
            call.Succeed(file);
            OpenResult result = await open.WaitAsync(Wait.Limit);
            await expire;
            Assert.AreEqual(result.Status == OpenStatus.Opened, result.Channel is not null);
            if (result.Channel is { } channel)
            {
                await channel.DisposeAsync().AsTask().WaitAsync(Wait.Limit);
            }

            Wait.Until(file.Closed);
        }
    }

    [TestMethod]
    public void A_device_never_prints_its_path() =>
        Assert.DoesNotContain("test", new OpenDevicePrinter(Device).ToString());

    // The slot is released on another thread, just after the event the test can see.
    private async Task AssertCanOpenAsync()
    {
        Task<OpenResult> open = Task.FromResult(default(OpenResult));
        Wait.Until(() =>
        {
            open = _opener.OpenAsync(Device, default);
            return !open.IsCompleted;
        });
        _files.Next().Fail(Win32Error.FileNotFound);
        Assert.AreEqual(OpenStatus.NotFound, (await open.WaitAsync(Wait.Limit)).Status);
    }

    private sealed record OpenDevicePrinter(PodDevice Device);

    /// <summary>Every open hangs until the test answers it.</summary>
    private sealed class HeldOpener : IDeviceFileOpener
    {
        private readonly BlockingCollection<OpenCall> _calls = [];

        public IDeviceFile? Open(string path, out uint error)
        {
            OpenCall call = new(path);
            _calls.Add(call);
            return call.WaitForAnswer(out error);
        }

        public OpenCall Next() =>
            _calls.TryTake(out OpenCall? call, Wait.Limit) ? call : throw new TimeoutException("Nothing was opened.");
    }

    private sealed class OpenCall(string path)
    {
        private readonly TaskCompletionSource<(IDeviceFile? File, uint Error)> _answer = new();

        public string Path => path;

        public void Succeed(IDeviceFile file) => _answer.TrySetResult((file, 0));

        public void Fail(uint error) => _answer.TrySetResult((null, error));

        public IDeviceFile? WaitForAnswer(out uint error)
        {
            (IDeviceFile? file, error) = _answer.Task.GetAwaiter().GetResult();
            return file;
        }
    }
}
