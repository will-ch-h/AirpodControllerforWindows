using AirpodController.Contracts;
using AirpodController.Platform.Interop;
using Microsoft.UI.Xaml;

namespace AirpodController.App;

public sealed partial class App : Application
{
    private readonly TrayIcon _tray;
    private readonly IPodSession _session;
    private MainWindow? _window;

    public App(TrayIcon tray, IPodSession session)
    {
        _tray = tray;
        _session = session;
        InitializeComponent();
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;
#if MEASURE
        UnhandledException += (_, e) => Measure.Failed(e.Exception);
#endif
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow(_session);
        _tray.Selected += _window.Toggle;

        // Phase 0 has no menu yet, so right click quits. Task B1 replaces this.
        _tray.MenuRequested += Exit;
#if MEASURE
        Measure.Run(_window, Exit);
#endif
    }
}
