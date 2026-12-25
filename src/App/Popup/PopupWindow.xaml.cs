using AirpodController.App.Flyout;
using AirpodController.App.Tray;
using AirpodController.Contracts;
using AirpodController.Platform.Interop;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace AirpodController.App.Popup;

/// <summary>
/// Shows briefly, at the bottom centre of the screen, that the AirPods connected, or that another device uses them
/// and offers to connect. Never takes focus.
/// </summary>
/// <remarks>Replaces AirPodsConnectPopup.qml.</remarks>
public sealed partial class PopupWindow : Window
{
    private const int WidthDip = 320;

    private static readonly TimeSpan ShowTime = TimeSpan.FromSeconds(4);

    /// <summary>Long enough to read it and reach the button.</summary>
    private static readonly TimeSpan OfferTime = TimeSpan.FromSeconds(10);

    private readonly FlyoutModel _model;
    private readonly TrayIcon _tray;
    private readonly DispatcherQueueTimer _hide;

    internal PopupWindow(FlyoutModel model, TrayIcon tray, ISettingsStore settings)
    {
        _model = model;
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
        _hide.IsRepeating = false;
        _hide.Tick += (_, _) => AppWindow.Hide();
    }

    internal void ShowConnected(string name, DeviceView device)
    {
        Status.Text = "Connected";
        ConnectButton.Visibility = Visibility.Collapsed;
        Batteries.Visibility = Visibility.Visible;
        First.Show(device.First);
        Second.Show(device.Second);
        CaseBattery.Show(device.Case?.Level.Percent is null ? null : device.Case with { Prefix = "Case" });
        Show(name, device, ShowTime);
    }

    internal void ShowUsedElsewhere(string name, DeviceView device)
    {
        Status.Text = "In use by another device";
        ConnectButton.IsEnabled = true;
        ConnectButton.Visibility = Visibility.Visible;
        Batteries.Visibility = Visibility.Collapsed;
        Show(name, device, OfferTime);
    }

    private async void OnConnect(object sender, RoutedEventArgs e)
    {
        _hide.Stop();
        ConnectButton.IsEnabled = false;
        Status.Text = "Connecting";
        bool connected = await _model.ConnectAsync();
        if (ConnectButton.Visibility != Visibility.Visible || !AppWindow.IsVisible)
        {
            // Already replaced by the connected message, or closed.
            return;
        }

        if (!connected)
        {
            Status.Text = "Couldn't connect";
            ConnectButton.IsEnabled = true;
        }
        else
        {
            Status.Text = "Connected";
        }

        _hide.Interval = ShowTime;
        _hide.Start();
    }

    private void Show(string name, DeviceView device, TimeSpan time)
    {
        DeviceName.Text = name;
        Picture.Source = FlyoutWindow.Load(device.Images.Right, Picture.Height);
        TrayPlacement.Center(AppWindow, _tray, Panel, WidthDip);
        AppWindow.Show(activateWindow: false);
        _hide.Stop();
        _hide.Interval = time;
        _hide.Start();
    }

    /// <summary>The flyout says the same and more.</summary>
    internal void Dismiss()
    {
        _hide.Stop();
        AppWindow.Hide();
    }
}
