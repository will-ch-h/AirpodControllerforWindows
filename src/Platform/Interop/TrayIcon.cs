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

    private const uint OpenMessage = PInvoke.WM_APP + 2;

    // NIN_KEYSELECT, a macro that the Windows metadata leaves out.
    private const uint KeySelect = PInvoke.NIN_SELECT | 1;

    private static TrayIcon? s_instance;

    private readonly uint _taskbarCreated;
    private string _tooltip;
    private HWND _window;
    private HICON _icon;
    private uint[]? _picture;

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

        _icon = TrayGlyph.Create();
        IsVisible = Show();
    }

    /// <summary>Left click, or Enter or Space with the icon focused.</summary>
    public event Action? Selected;

    /// <summary>Right click, or the context-menu key. Carries the screen position in pixels.</summary>
    public event Action<int, int>? MenuRequested;

    /// <summary>The user selected the message from <see cref="Notify"/>.</summary>
    public event Action? NotificationSelected;

    /// <summary>Raised on the tray's thread after <see cref="RequestOpen"/>.</summary>
    public event Action? OpenRequested;

    /// <summary>Raised on the tray's thread when <see cref="IconSize"/> may have changed.</summary>
    public event Action? SizeChanged;

    /// <summary>The width and height of the icon, in pixels.</summary>
    public static int IconSize => TrayGlyph.Size;

    /// <summary>False until Explorer accepts the icon, for example early in sign-in.</summary>
    public bool IsVisible { get; private set; }

    /// <summary>For tests, which stand in for Explorer.</summary>
    internal HWND Window => _window;

    /// <summary>Raises <see cref="OpenRequested"/> on the tray's thread. Safe to call from any thread.</summary>
    public void RequestOpen() => PInvoke.PostMessage(_window, OpenMessage, default, default);

    public void SetTooltip(string tooltip)
    {
        if (tooltip != _tooltip)
        {
            _tooltip = tooltip;
            IsVisible = Show();
        }
    }

    /// <summary>Shows a picture as the icon, or the usual glyph for null.</summary>
    /// <param name="pixels">A square of <see cref="IconSize"/>, rows from the top, each pixel 0xAARRGGBB.</param>
    public void SetPicture(uint[]? pixels)
    {
        if (!_window.IsNull && pixels != _picture)
        {
            _picture = pixels;
            Redraw();
        }
    }

    /// <summary>Shows a Windows notification. Held back while the user does not want to be disturbed.</summary>
    public void Notify(string title, string text)
    {
        NOTIFYICONDATAW data = NewData();
        data.uFlags = NOTIFY_ICON_DATA_FLAGS.NIF_INFO;
        data.dwInfoFlags = NOTIFY_ICON_INFOTIP_FLAGS.NIIF_INFO | NOTIFY_ICON_INFOTIP_FLAGS.NIIF_RESPECT_QUIET_TIME;
        Copy(title, data.szInfoTitle.AsSpan());
        Copy(text, data.szInfo.AsSpan());
        PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_MODIFY, &data);
    }

    /// <summary>Where the icon is on screen, in pixels. Null if the shell will not say.</summary>
    public (int X, int Y, int Width, int Height)? GetBounds()
    {
        NOTIFYICONIDENTIFIER id = new() { cbSize = (uint)sizeof(NOTIFYICONIDENTIFIER), hWnd = _window, uID = IconId };
        RECT area;
        return PInvoke.Shell_NotifyIconGetRect(&id, &area).Succeeded
            ? (area.left, area.top, area.right - area.left, area.bottom - area.top)
            : null;
    }

    public void Dispose()
    {
        if (_window.IsNull)
        {
            return;
        }

        NOTIFYICONDATAW data = NewData();
        PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_DELETE, &data);
        PInvoke.DestroyWindow(_window);
        PInvoke.DestroyIcon(_icon);
        _window = HWND.Null;
        s_instance = null;
    }

    private bool Show()
    {
        NOTIFYICONDATAW data = NewData();
        data.uFlags = NOTIFY_ICON_DATA_FLAGS.NIF_MESSAGE | NOTIFY_ICON_DATA_FLAGS.NIF_ICON
            | NOTIFY_ICON_DATA_FLAGS.NIF_TIP | NOTIFY_ICON_DATA_FLAGS.NIF_SHOWTIP;
        data.uCallbackMessage = CallbackMessage;
        data.hIcon = _icon;
        Copy(_tooltip, data.szTip.AsSpan());

        // Modify first: Windows also sends TaskbarCreated on a DPI change, when the icon still exists.
        if (PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_MODIFY, &data))
        {
            return true;
        }

        if (!PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_ADD, &data))
        {
            return false;
        }

        data.Anonymous.uVersion = PInvoke.NOTIFYICON_VERSION_4;
        PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_SETVERSION, &data);
        return true;
    }

    // The last element stays zero as the terminator.
    private static void Copy(string text, Span<char> target) =>
        text.AsSpan(0, Math.Min(text.Length, target.Length - 1)).CopyTo(target);

    private void Redraw()
    {
        HICON old = _icon;
        _icon = _picture is null ? HICON.Null : TrayGlyph.Create(_picture);
        if (_icon.IsNull)
        {
            _icon = TrayGlyph.Create();
        }

        IsVisible = Show();
        PInvoke.DestroyIcon(old);
    }

    private NOTIFYICONDATAW NewData() => new()
    {
        cbSize = (uint)sizeof(NOTIFYICONDATAW),
        hWnd = _window,
        uID = IconId,
    };

    private bool Handle(uint message, WPARAM wParam, LPARAM lParam)
    {
        if (message == _taskbarCreated)
        {
            Redraw();
            return true;
        }

        switch (message)
        {
            case OpenMessage:
                OpenRequested?.Invoke();
                return true;
            case PInvoke.WM_DPICHANGED:
                Redraw();
                SizeChanged?.Invoke();
                return true;
            case PInvoke.WM_SETTINGCHANGE:
                // Only theme and contrast changes matter; many unrelated settings also send this message.
                if (IsAppearanceChange(wParam, lParam))
                {
                    Redraw();
                }

                return false;
            case CallbackMessage:
                break;
            default:
                return false;
        }

        switch ((uint)(lParam.Value & 0xFFFF))
        {
            case PInvoke.NIN_SELECT:
            case KeySelect:
                Selected?.Invoke();
                break;
            case PInvoke.NIN_BALLOONUSERCLICK:
                NotificationSelected?.Invoke();
                break;
            case PInvoke.WM_CONTEXTMENU:
                // Version 4 packs signed screen coordinates into wParam.
                MenuRequested?.Invoke((short)(wParam.Value & 0xFFFF), (short)(wParam.Value >> 16 & 0xFFFF));
                break;
        }

        return true;
    }

    private static bool IsAppearanceChange(WPARAM wParam, LPARAM lParam) =>
        wParam.Value == (nuint)SYSTEM_PARAMETERS_INFO_ACTION.SPI_SETHIGHCONTRAST
        || (lParam.Value != 0
            && MemoryMarshal.CreateReadOnlySpanFromNullTerminated((char*)lParam.Value) is "ImmersiveColorSet");

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static LRESULT WindowProc(HWND window, uint message, WPARAM wParam, LPARAM lParam) =>
        s_instance is { } tray && tray.Handle(message, wParam, lParam)
            ? new LRESULT(0)
            : PInvoke.DefWindowProc(window, message, wParam, lParam);
}
