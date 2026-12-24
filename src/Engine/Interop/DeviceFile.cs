using System.Runtime.InteropServices;
using AirpodController.Engine.Transport;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Storage.FileSystem;

namespace AirpodController.Engine.Interop;

/// <summary>Opens a device for overlapped reads and writes.</summary>
/// <remarks>Ported from winl2capsocket.cpp:129-132.</remarks>
internal sealed unsafe class DeviceFileOpener : IDeviceFileOpener
{
    public IDeviceFile? Open(string path, out uint error)
    {
        SafeFileHandle handle = OpenHandle(path, out error);
        if (!handle.IsInvalid)
        {
            try
            {
                DeviceFile file = new(handle);
                error = Win32Error.Success;
                return file;
            }
            catch (Exception)
            {
                // Binding reports failure only by throwing, and this runs on a thread where that would end the process.
                error = Win32Error.InvalidHandle;
            }
        }

        handle.Dispose();
        return null;
    }

    internal static SafeFileHandle OpenHandle(string path, out uint error)
    {
        fixed (char* name = path)
        {
            HANDLE handle = PInvoke.CreateFile(
                name,
                (uint)(GENERIC_ACCESS_RIGHTS.GENERIC_READ | GENERIC_ACCESS_RIGHTS.GENERIC_WRITE),
                FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE,
                null,
                FILE_CREATION_DISPOSITION.OPEN_EXISTING,
                FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_OVERLAPPED,
                HANDLE.Null);
            error = (uint)Marshal.GetLastPInvokeError();
            return new SafeFileHandle(handle, ownsHandle: true);
        }
    }
}

/// <summary>Overlapped I/O on one handle, completed by the thread pool.</summary>
/// <remarks>
/// Each operation has its own OVERLAPPED, which pins the buffer and is freed only in the completion callback. That
/// callback runs even after the handle and the bound handle are closed, so nothing is freed early. If the driver
/// never completes an operation, its few hundred bytes are leaked on purpose.
/// </remarks>
internal sealed unsafe class DeviceFile : IDeviceFile
{
    private readonly SafeFileHandle _handle;
    private readonly ThreadPoolBoundHandle _bound;
    private volatile bool _closed;

    /// <summary>Takes ownership of <paramref name="handle"/>, unless it throws.</summary>
    public DeviceFile(SafeFileHandle handle)
    {
        _bound = ThreadPoolBoundHandle.BindHandle(handle);
        _handle = handle;
    }

    public IPendingIo Read(byte[] buffer) => Start(buffer, isWrite: false);

    public IPendingIo Write(byte[] buffer) => Start(buffer, isWrite: true);

    public void Close()
    {
        // Set before cancelling: an operation started too late to be cancelled here sees it and cancels itself.
        _closed = true;
        Interlocked.MemoryBarrier();
        CancelIo(null);
        _handle.Dispose();
        _bound.Dispose();
    }

    private PendingIo Start(byte[] buffer, bool isWrite)
    {
        PendingIo io = new(this);
        bool added = false;
        try
        {
            // Keeps the handle from closing, and its value from being reused, during the calls below.
            _handle.DangerousAddRef(ref added);
            io.Start(new HANDLE(_handle.DangerousGetHandle()), buffer, isWrite);
        }
        catch (ObjectDisposedException)
        {
            io.FailBeforeStart(Win32Error.InvalidHandle);
        }
        finally
        {
            if (added)
            {
                _handle.DangerousRelease();
            }
        }

        return io;
    }

    // Null means every operation on this handle. A failure means there was nothing left to cancel.
    private void CancelIo(NativeOverlapped* overlapped)
    {
        bool added = false;
        try
        {
            _handle.DangerousAddRef(ref added);
            _ = PInvoke.CancelIoEx(new HANDLE(_handle.DangerousGetHandle()), overlapped);
        }
        catch (ObjectDisposedException)
        {
            // Closing already cancelled everything.
        }
        finally
        {
            if (added)
            {
                _handle.DangerousRelease();
            }
        }
    }

    private sealed class PendingIo(DeviceFile file) : IPendingIo
    {
        private readonly TaskCompletionSource<IoResult> _completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        // Guards the pointer, so a cancel can never reach an OVERLAPPED that was freed and reused.
        private readonly Lock _gate = new();
        private NativeOverlapped* _overlapped;
        private bool _started;
        private bool _cancelRequested;

        public Task<IoResult> Completion => _completion.Task;

        public void Start(HANDLE handle, byte[] buffer, bool isWrite)
        {
            NativeOverlapped* overlapped = file._bound.UnsafeAllocateNativeOverlapped(OnCompleted, this, buffer);
            _overlapped = overlapped;

            // Pinned by the OVERLAPPED until it is freed, not only until this method returns.
            byte* data = (byte*)Marshal.UnsafeAddrOfPinnedArrayElement(buffer, 0);
            bool ok = isWrite
                ? PInvoke.WriteFile(handle, data, (uint)buffer.Length, null, overlapped)
                : PInvoke.ReadFile(handle, data, (uint)buffer.Length, null, overlapped);
            uint error = ok ? Win32Error.Success : (uint)Marshal.GetLastPInvokeError();

            // MoreData is a warning, not a failure: Windows still queues a completion for it.
            if (error is not (Win32Error.Success or Win32Error.IoPending or Win32Error.MoreData))
            {
                Finish(error, 0);
                return;
            }

            bool cancel;
            lock (_gate)
            {
                _started = true;
                cancel = _cancelRequested;
            }

            if (cancel || file._closed)
            {
                CancelStarted();
            }
        }

        public void FailBeforeStart(uint error) => _completion.TrySetResult(new IoResult(error, 0));

        public void Cancel()
        {
            lock (_gate)
            {
                _cancelRequested = true;
                if (!_started)
                {
                    return;
                }
            }

            CancelStarted();
        }

        private static void OnCompleted(uint error, uint bytes, NativeOverlapped* overlapped) =>
            ((PendingIo)ThreadPoolBoundHandle.GetNativeOverlappedState(overlapped)!).Finish(error, bytes);

        private void CancelStarted()
        {
            lock (_gate)
            {
                if (_overlapped != null)
                {
                    file.CancelIo(_overlapped);
                }
            }
        }

        private void Finish(uint error, uint bytes)
        {
            lock (_gate)
            {
                file._bound.FreeNativeOverlapped(_overlapped);
                _overlapped = null;
            }

            _completion.SetResult(new IoResult(error, bytes));
        }
    }
}
