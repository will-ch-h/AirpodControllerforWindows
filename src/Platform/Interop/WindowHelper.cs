using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace AirpodController.Platform.Interop;

public static class WindowHelper
{
    public static uint GetDpi(nint window) => PInvoke.GetDpiForWindow(new HWND(window));

    /// <summary>Works only while Windows lets this process take focus, such as right after a tray click.</summary>
    public static void BringToFront(nint window) => PInvoke.SetForegroundWindow(new HWND(window));

    /// <summary>Lets another process take focus once. Used when a second launch hands over to the first.</summary>
    public static void AllowForeground(uint processId) => PInvoke.AllowSetForegroundWindow(processId);

    /// <summary>Makes a window fully transparent while it can still take focus and own a menu.</summary>
    public static void MakeTransparent(nint window)
    {
        HWND handle = new(window);
        nint style = PInvoke.GetWindowLongPtr(handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        PInvoke.SetWindowLongPtr(
            handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, style | (nint)WINDOW_EX_STYLE.WS_EX_LAYERED);
        PInvoke.SetLayeredWindowAttributes(handle, default, 0, LAYERED_WINDOW_ATTRIBUTES_FLAGS.LWA_ALPHA);
    }
}
