using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace AirpodController.Platform.Interop;

/// <summary>
/// The notification-area icon and the hidden window that receives its messages. Create, use and dispose it on
/// one thread that pumps messages. At most one may exist at a time.
/// </summary>
/// <remarks>
/// The window is top-level, not message-only, because Explorer broadcasts "TaskbarCreated" to top-level windows
/// only. That broadcast is how the icon comes back after Explorer restarts.
/// </remarks>
public sealed unsafe class TrayIcon : IDisposable
{
    private const string ClassName = "AirpodController.Tray";
    private const uint IconId = 1;
    private const uint CallbackMessage = PInvoke.WM_APP + 1;

    // NIN_KEYSELECT, a macro that the Windows metadata leaves out.
    private const uint KeySelect = PInvoke.NIN_SELECT | 1;

    private static TrayIcon? s_instance;

    private readonly uint _taskbarCreated;
    private readonly string _tooltip;
    private HWND _window;

    public TrayIcon(string tooltip)
    {
        if (s_instance is not null)
        {
            throw new InvalidOperationException("The tray icon already exists.");
        }

        _tooltip = tooltip;
        _taskbarCreated = PInvoke.RegisterWindowMessage("TaskbarCreated");
        HINSTANCE module = new(PInvoke.GetModuleHandle((PCWSTR)null).Value);

        fixed (char* className = ClassName)
        {
            WNDCLASSEXW windowClass = new()
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                lpfnWndProc = &WindowProc,
                hInstance = module,
                lpszClassName = className,
            };

            // Fails harmlessly if a previous instance in this process already registered the class.
            _ = PInvoke.RegisterClassEx(&windowClass);
            s_instance = this;
            _window = PInvoke.CreateWindowEx(
                0, className, className, WINDOW_STYLE.WS_POPUP, 0, 0, 0, 0, HWND.Null, HMENU.Null, module, null);
        }

        if (_window.IsNull)
        {
            s_instance = null;
            Marshal.ThrowExceptionForHR(Marshal.GetHRForLastWin32Error());
        }

        IsVisible = Add();
    }

    /// <summary>Left click, or Enter or Space with the icon focused.</summary>
    public event Action? Selected;

    /// <summary>Right click, or the context-menu key.</summary>
    public event Action? MenuRequested;

    /// <summary>False until Explorer accepts the icon, for example early in sign-in.</summary>
    public bool IsVisible { get; private set; }

    public void Dispose()
    {
        if (_window.IsNull)
        {
            return;
        }

        NOTIFYICONDATAW data = NewData();
        PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_DELETE, &data);
        PInvoke.DestroyWindow(_window);
        _window = HWND.Null;
        s_instance = null;
    }

    private bool Add()
    {
        NOTIFYICONDATAW data = NewData();
        data.uFlags = NOTIFY_ICON_DATA_FLAGS.NIF_MESSAGE | NOTIFY_ICON_DATA_FLAGS.NIF_ICON
            | NOTIFY_ICON_DATA_FLAGS.NIF_TIP | NOTIFY_ICON_DATA_FLAGS.NIF_SHOWTIP;
        data.uCallbackMessage = CallbackMessage;

        // Placeholder. Task B1 draws the real icon.
        data.hIcon = PInvoke.LoadIcon(HINSTANCE.Null, PInvoke.IDI_APPLICATION);

        // The last element stays zero as the terminator.
        Span<char> tip = data.szTip.AsSpan();
        _tooltip.AsSpan(0, Math.Min(_tooltip.Length, tip.Length - 1)).CopyTo(tip);

        if (!PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_ADD, &data))
        {
            return false;
        }

        data.Anonymous.uVersion = PInvoke.NOTIFYICON_VERSION_4;
        PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_SETVERSION, &data);
        return true;
    }

    private NOTIFYICONDATAW NewData() => new()
    {
        cbSize = (uint)sizeof(NOTIFYICONDATAW),
        hWnd = _window,
        uID = IconId,
    };

    private bool Handle(uint message, LPARAM lParam)
    {
        if (message == _taskbarCreated)
        {
            IsVisible = Add();
            return true;
        }

        if (message != CallbackMessage)
        {
            return false;
        }

        switch ((uint)(lParam.Value & 0xFFFF))
        {
            case PInvoke.NIN_SELECT:
            case KeySelect:
                Selected?.Invoke();
                break;
            case PInvoke.WM_CONTEXTMENU:
                MenuRequested?.Invoke();
                break;
        }

        return true;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static LRESULT WindowProc(HWND window, uint message, WPARAM wParam, LPARAM lParam) =>
        s_instance is { } tray && tray.Handle(message, lParam)
            ? new LRESULT(0)
            : PInvoke.DefWindowProc(window, message, wParam, lParam);
}
