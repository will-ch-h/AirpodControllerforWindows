using Windows.Win32;
using Windows.Win32.Foundation;

namespace AirpodController.Platform.Interop;

public static class WindowDpi
{
    public static uint Get(nint window) => PInvoke.GetDpiForWindow(new HWND(window));
}
