using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Power;
using Windows.Win32.UI.WindowsAndMessaging;

namespace AirpodController.Platform.Interop;

/// <summary>Reports sleep and wake.</summary>
/// <remarks>
/// Replaces windowssleepmonitor.*, which waited for a broadcast that a message-only window never receives.
/// </remarks>
public sealed unsafe class PowerEvents : IDisposable
{
    private readonly GCHandle _self;
    private void* _registration;

    /// <summary>The callbacks run on a system thread and must return quickly: Windows waits before sleeping.</summary>
    public PowerEvents(Action suspending, Action resumed)
    {
        _self = GCHandle.Alloc(new Handlers(suspending, resumed));
        DEVICE_NOTIFY_SUBSCRIBE_PARAMETERS parameters = new()
        {
            Callback = &OnPower,
            Context = (void*)GCHandle.ToIntPtr(_self),
        };
        void* registration;
        if (PInvoke.PowerRegisterSuspendResumeNotification(
                REGISTER_NOTIFICATION_FLAGS.DEVICE_NOTIFY_CALLBACK, new HANDLE(&parameters), &registration)
            == WIN32_ERROR.ERROR_SUCCESS)
        {
            _registration = registration;
        }
    }

    public bool IsActive => _registration != null;

    public void Dispose()
    {
        // The handlers are never freed: a callback may still be running, and this object lives as long as the app.
        if (_registration != null)
        {
            _ = PInvoke.PowerUnregisterSuspendResumeNotification(new HPOWERNOTIFY((nint)_registration));
            _registration = null;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint OnPower(void* context, uint type, void* setting)
    {
        try
        {
            Handlers handlers = (Handlers)GCHandle.FromIntPtr((nint)context).Target!;
            if (type == PInvoke.PBT_APMSUSPEND)
            {
                handlers.Suspending();
            }
            else if (type == PInvoke.PBT_APMRESUMEAUTOMATIC)
            {
                // Sent for every wake, whether or not a person caused it.
                handlers.Resumed();
            }
        }
        catch (Exception)
        {
            // An exception must not cross into Windows.
        }

        return 0;
    }

    private sealed record Handlers(Action Suspending, Action Resumed);
}
