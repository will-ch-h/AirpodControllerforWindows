using AirpodController.App.Flyout;
using AirpodController.App.Tray;
using AirpodController.Contracts;
using AirpodController.Platform.Interop;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace AirpodController.App.Popup;

/// <summary>Shows for 4 seconds, at the bottom centre of the screen, that the AirPods connected. Never takes focus.</summary>
/// <remarks>Replaces AirPodsConnectPopup.qml.</remarks>
public sealed partial class PopupWindow : Window
{
    private const int WidthDip = 320;

    private static readonly TimeSpan ShowTime = TimeSpan.FromSeconds(4);

    private readonly TrayIcon _tray;
    private readonly DispatcherQueueTimer _hide;

    internal PopupWindow(TrayIcon tray, ISettingsStore settings)
    {
        _tray = tray;
        InitializeComponent();
        Title = "AirPods connected";
        Transparency.Attach(this, Root, settings, "SolidPopupStyle", () => new ActiveAcrylicBackdrop());

        // Do not cast AppWindow.Presenter: it throws under Native AOT, and nothing warns about it at build time.
        OverlappedPresenter presenter = OverlappedPresenter.Create();
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
        presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;
        WindowHelper.NeverActivate(WinRT.Interop.WindowNative.GetWindowHandle(this));

        _hide = DispatcherQueue.CreateTimer();
        _hide.Interval = ShowTime;
        _hide.IsRepeating = false;
        _hide.Tick += (_, _) => AppWindow.Hide();
    }

    internal void Show(string name, DeviceView device)
    {
        DeviceName.Text = name;
        Picture.Source = FlyoutWindow.Load(device.Images.Right, Picture.Height);
        First.Show(device.First);
        Second.Show(device.Second);
        CaseBattery.Show(device.Case?.Level.Percent is null ? null : device.Case with { Prefix = "Case" });
        TrayPlacement.Center(AppWindow, _tray, Panel, WidthDip);
        AppWindow.Show(activateWindow: false);
        _hide.Start();
    }

    /// <summary>The flyout says the same and more.</summary>
    internal void Dismiss()
    {
        _hide.Stop();
        AppWindow.Hide();
    }
}
