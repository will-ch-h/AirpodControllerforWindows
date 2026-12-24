using AirpodController.Platform.Interop;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace AirpodController.Platform.Tests;

/// <summary>Uses a real icon in the real notification area, so it needs a signed-in desktop.</summary>
[TestClass]
[DoNotParallelize]
public sealed unsafe class TrayIconTests
{
    private const uint Callback = PInvoke.WM_APP + 1;

    [TestMethod]
    public void Icon_returns_after_Explorer_forgets_it()
    {
        using TrayIcon tray = new("test");
        Assert.IsTrue(tray.IsVisible);
        Assert.IsTrue(ShellHasIcon(tray.Window));

        // What an Explorer restart does: the icon is gone, then TaskbarCreated arrives.
        NOTIFYICONDATAW data = new() { cbSize = (uint)sizeof(NOTIFYICONDATAW), hWnd = tray.Window, uID = 1 };
        PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_DELETE, &data);
        Assert.IsFalse(ShellHasIcon(tray.Window));

        Send(tray, PInvoke.RegisterWindowMessage("TaskbarCreated"), 0, 0);
        Assert.IsTrue(tray.IsVisible);
        Assert.IsTrue(ShellHasIcon(tray.Window));
    }

    [TestMethod]
    public void Icon_stays_visible_when_TaskbarCreated_arrives_without_a_restart()
    {
        using TrayIcon tray = new("test");
        Send(tray, PInvoke.RegisterWindowMessage("TaskbarCreated"), 0, 0);
        Assert.IsTrue(tray.IsVisible);
        Assert.IsTrue(ShellHasIcon(tray.Window));
    }

    [TestMethod]
    public void Shell_messages_raise_the_matching_event()
    {
        using TrayIcon tray = new("test");
        List<string> events = [];
        tray.Selected += () => events.Add("selected");
        tray.MenuRequested += (x, y) => events.Add($"menu {x},{y}");

        Send(tray, Callback, 0, (nint)PInvoke.NIN_SELECT);
        Send(tray, Callback, 0, (nint)(PInvoke.NIN_SELECT | 1));

        // A monitor left of the primary one has negative coordinates.
        Send(tray, Callback, unchecked((ushort)-200) | (50u << 16), (nint)PInvoke.WM_CONTEXTMENU);

        Assert.AreEqual("selected, selected, menu -200,50", string.Join(", ", events));
    }

    [TestMethod]
    public void Tooltip_longer_than_the_shell_allows_is_accepted()
    {
        using TrayIcon tray = new("test");
        tray.SetTooltip(new string('x', 1000));
        Assert.IsTrue(tray.IsVisible);
    }

    [TestMethod]
    public void Dispose_removes_the_icon_and_allows_another()
    {
        TrayIcon first = new("test");
        HWND window = first.Window;
        first.Dispose();
        first.Dispose();
        Assert.IsFalse(ShellHasIcon(window));

        using TrayIcon second = new("test");
        Assert.IsTrue(second.IsVisible);
    }

    private static void Send(TrayIcon tray, uint message, nuint wParam, nint lParam) =>
        PInvoke.SendMessage(tray.Window, message, wParam, lParam);

    private static bool ShellHasIcon(HWND window)
    {
        NOTIFYICONIDENTIFIER id = new() { cbSize = (uint)sizeof(NOTIFYICONIDENTIFIER), hWnd = window, uID = 1 };
        RECT area;
        return PInvoke.Shell_NotifyIconGetRect(&id, &area).Succeeded;
    }
}
