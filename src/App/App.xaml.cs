using AirpodController.App.Flyout;
using AirpodController.App.Settings;
using AirpodController.App.Tray;
using AirpodController.Contracts;
using AirpodController.Platform.Interop;
using Microsoft.UI.Xaml;

namespace AirpodController.App;

public sealed partial class App : Application
{
    private readonly TrayIcon _tray;
    private readonly IPodSession _session;
    private readonly bool _startHidden;
    private FlyoutWindow? _flyout;
    private SettingsWindow? _settings;
    private TrayMenu? _menu;

    public App(TrayIcon tray, IPodSession session, bool startHidden)
    {
        _tray = tray;
        _session = session;
        _startHidden = startHidden;
        InitializeComponent();
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;
#if MEASURE
        UnhandledException += (_, e) => Measure.Failed(e.Exception);
        if (Enum.TryParse(Environment.GetEnvironmentVariable("AIRPOD_THEME"), out ApplicationTheme theme))
        {
            RequestedTheme = theme;
        }
#endif
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _flyout = new FlyoutWindow(_session, _tray, OpenSettings);
        _menu = new TrayMenu(_session, new(_flyout.Open, OpenSettings, Quit));
        _tray.Selected += _flyout.Toggle;
        _tray.OpenRequested += _flyout.Open;
        _tray.MenuRequested += _menu.Show;

        _session.StateChanged += state => _flyout.DispatcherQueue.TryEnqueue(() => UpdateTooltip(state));
        UpdateTooltip(_session.Current);
#if MEASURE
        Measure.Run(_flyout, Quit);
#else
        if (!_startHidden)
        {
            _flyout.Open();
        }
#endif
    }

    private void UpdateTooltip(PodState state) => _tray.SetTooltip(TrayText.Tooltip(state));

    private void OpenSettings()
    {
        if (_settings is null)
        {
            _settings = new SettingsWindow();
            _settings.Closed += (_, _) => _settings = null;
        }

        _settings.Activate();
        WindowHelper.BringToFront(WinRT.Interop.WindowNative.GetWindowHandle(_settings));
    }

    // Program disposes the tray icon and the session once the message loop ends.
    private void Quit() => Exit();
}
