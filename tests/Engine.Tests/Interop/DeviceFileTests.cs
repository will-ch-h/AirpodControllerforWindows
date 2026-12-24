using System.IO.Pipes;
using AirpodController.Contracts;
using AirpodController.Engine.Interop;
using AirpodController.Engine.Tests.Transport;
using AirpodController.Engine.Transport;
using Microsoft.Win32.SafeHandles;

namespace AirpodController.Engine.Tests.Interop;

/// <summary>Real overlapped I/O against a local named pipe, which stands in for the driver.</summary>
[TestClass]
public sealed class DeviceFileTests : IDisposable
{
    private readonly string _name = $"AirpodController.Tests.{Guid.NewGuid():N}";
    private readonly NamedPipeServerStream _server;

    public DeviceFileTests() => _server = NewServer(_name);

    private string PipePath => @"\\.\pipe\" + _name;

    public void Dispose() => _server.Dispose();

    [TestMethod]
    public async Task Messages_go_both_ways()
    {
        IDeviceFile file = Open();
        byte[] buffer = new byte[16];
        IPendingIo pending = file.Read(buffer);
        Assert.IsFalse(pending.Completion.IsCompleted);
        await _server.WriteAsync(new byte[] { 1, 2, 3 });
        Assert.AreEqual(new IoResult(0, 3), await Finished(pending));
        Assert.AreEqual("010203", Convert.ToHexString(buffer, 0, 3));

        // This time the data is already there when the read starts.
        await _server.WriteAsync(new byte[] { 4 });
        Assert.AreEqual(new IoResult(0, 1), await Finished(file.Read(buffer)));

        Task<int> received = _server.ReadAsync(buffer).AsTask();
        Assert.AreEqual(new IoResult(0, 2), await Finished(file.Write([5, 6])));
        Assert.AreEqual(2, await received.WaitAsync(Wait.Limit));
        file.Close();
    }

    [TestMethod]
    public async Task Pinned_buffer_receives_data_after_garbage_collection()
    {
        IDeviceFile file = Open();
        IPendingIo[] pending = new IPendingIo[1];
        byte[] buffer = StartReadAmongGarbage(file, pending);
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);

        await _server.WriteAsync(new byte[] { 7, 8, 9 });
        Assert.AreEqual(new IoResult(0, 3), await Finished(pending[0]));
        Assert.AreEqual("070809", Convert.ToHexString(buffer, 0, 3));
        file.Close();
    }

    [TestMethod]
    public async Task Cancel_completes_the_read_and_the_file_stays_usable()
    {
        IDeviceFile file = Open();
        IPendingIo read = file.Read(new byte[16]);
        read.Cancel();
        Assert.AreEqual(Win32Error.OperationAborted, (await Finished(read)).Error);
        read.Cancel(); // too late, harmless

        await _server.WriteAsync(new byte[] { 1 });
        Assert.AreEqual(new IoResult(0, 1), await Finished(file.Read(new byte[16])));
        file.Close();
    }

    [TestMethod]
    public async Task Removal_ends_a_pending_read_and_later_calls()
    {
        IDeviceFile file = Open();
        IPendingIo read = file.Read(new byte[16]);
        _server.Dispose();
        Assert.AreNotEqual(0u, (await Finished(read)).Error);
        Assert.AreNotEqual(0u, (await Finished(file.Read(new byte[16]))).Error);
        Assert.AreNotEqual(0u, (await Finished(file.Write([1]))).Error);
        file.Close();
    }

    [TestMethod]
    public async Task Close_ends_everything_pending()
    {
        IDeviceFile file = Open();
        IPendingIo read = file.Read(new byte[16]);
        file.Close();
        Assert.AreNotEqual(0u, (await Finished(read)).Error);
        Assert.AreEqual(Win32Error.InvalidHandle, (await Finished(file.Read(new byte[16]))).Error);
        Assert.AreEqual(Win32Error.InvalidHandle, (await Finished(file.Write([1]))).Error);
        read.Cancel();
        file.Close();
    }

    [TestMethod]
    public async Task Racing_reads_cancels_and_close_always_complete()
    {
        for (int i = 0; i < 200; i++)
        {
            using NamedPipeServerStream server = NewServer(_name + i);
            IDeviceFile file = Open(PipePath + i, server);
            IPendingIo[] reads = new IPendingIo[8];
            Task start = Task.Run(() =>
            {
                for (int r = 0; r < reads.Length; r++)
                {
                    IPendingIo read = file.Read(new byte[16]);
                    reads[r] = read;
                    _ = Task.Run(read.Cancel);
                }
            });
            Task send = Task.Run(() =>
            {
                try
                {
                    server.Write([1, 2]);
                }
                catch (IOException)
                {
                    // The other end closed first.
                }
            });
            await Task.WhenAll(start, send, Task.Run(file.Close)).WaitAsync(Wait.Limit);
            await Task.WhenAll(reads.Select(r => r.Completion)).WaitAsync(Wait.Limit);
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Message_too_big_for_the_buffer_reports_more_data(bool alreadyWaiting)
    {
        SafeFileHandle handle = DeviceFileOpener.OpenHandle(PipePath, out _);
        _server.WaitForConnection();

        // A second view of the handle, only to switch it to whole messages like the driver.
        using SafePipeHandle view = new(handle.DangerousGetHandle(), ownsHandle: false);
        using (NamedPipeClientStream mode = new(PipeDirection.InOut, isAsync: false, isConnected: true, view))
        {
            mode.ReadMode = PipeTransmissionMode.Message;
        }

        DeviceFile file = new(handle);
        byte[] message = [1, 2, 3, 4, 5, 6];
        IPendingIo? read = alreadyWaiting ? file.Read(new byte[4]) : null;
        await _server.WriteAsync(message);
        read ??= file.Read(new byte[4]);
        Assert.AreEqual(new IoResult(Win32Error.MoreData, 4), await Finished(read));
        file.Close();
    }

    [TestMethod]
    public async Task The_whole_channel_works_over_real_io()
    {
        await using DriverChannel channel = new(Open(), TimeProvider.System, Log.None);
        TaskCompletionSource<string> received = new();
        Task<ChannelEnd> receive =
            channel.ReceiveAsync(m => received.TrySetResult(Convert.ToHexString(m)), CancellationToken.None);
        await _server.WriteAsync(new byte[] { 1, 2 });
        Assert.AreEqual("0102", await received.Task.WaitAsync(Wait.Limit));

        byte[] buffer = new byte[16];
        Task<int> arrived = _server.ReadAsync(buffer).AsTask();
        Assert.AreEqual(WriteResult.Sent, await channel.WriteAsync(new byte[] { 3 }, default));
        Assert.AreEqual(1, await arrived.WaitAsync(Wait.Limit));

        await channel.DisposeAsync();
        Assert.AreEqual(ChannelEnd.Closed, await receive.WaitAsync(Wait.Limit));
    }

    [TestMethod]
    public void Opening_something_missing_gives_an_error()
    {
        Assert.IsNull(new DeviceFileOpener().Open(PipePath + "missing", out uint error));
        Assert.AreEqual(Win32Error.FileNotFound, error);
    }

    // Buffered, so a write does not wait for the other end to read it.
    private static NamedPipeServerStream NewServer(string name) => new(
        name,
        PipeDirection.InOut,
        1,
        PipeTransmissionMode.Message,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
        inBufferSize: 4096,
        outBufferSize: 4096);

    // Leaves holes below the buffer, so an unpinned one would be moved by the collection.
    private static byte[] StartReadAmongGarbage(IDeviceFile file, IPendingIo[] pending)
    {
        for (int i = 0; i < 1000; i++)
        {
            _ = new byte[1000];
        }

        byte[] buffer = new byte[16];
        pending[0] = file.Read(buffer);
        return buffer;
    }

    private static Task<IoResult> Finished(IPendingIo io) => io.Completion.WaitAsync(Wait.Limit);

    private static IDeviceFile Open(string path, NamedPipeServerStream server)
    {
        IDeviceFile? file = new DeviceFileOpener().Open(path, out uint error);
        Assert.AreEqual(0u, error);
        server.WaitForConnection(); // already connected, so this returns at once
        return file!;
    }

    private IDeviceFile Open() => Open(PipePath, _server);
}
