using AirpodController.App.Flyout;
using AirpodController.App.Settings;
using AirpodController.App.Tray;
using AirpodController.Contracts;
using AirpodController.Platform.Interop;
using AirpodController.Platform.Settings;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace AirpodController.App;

public sealed partial class App : Application
{
    private readonly TrayIcon _tray;
    private readonly IPodSession _session;
    private readonly SettingsStore _store;
    private readonly bool _startHidden;
    private FlyoutWindow? _flyout;
    private FlyoutModel? _model;
    private SettingsWindow? _settings;
    private TrayMenu? _menu;

    public App(TrayIcon tray, IPodSession session, SettingsStore store, bool startHidden)
    {
        _tray = tray;
        _session = session;
        _store = store;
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

    /// <summary>Created on first use, because the window costs memory that a tray-only session never needs.</summary>
    private FlyoutWindow Flyout => _flyout ??= new FlyoutWindow(_model!, _tray, OpenSettings);

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        DispatcherQueue ui = DispatcherQueue.GetForCurrentThread();
        void Post(Action action) => ui.TryEnqueue(() => action());

        // The model starts now so it can remember the last battery. Its window waits for the first click.
        _model = new FlyoutModel(_session, Post);
        _menu = new TrayMenu(_session, new(() => Flyout.Open(), OpenSettings, Quit));
        _tray.Selected += () => Flyout.Toggle();
        _tray.OpenRequested += () => Flyout.Open();
        _tray.MenuRequested += _menu.Show;

        _session.StateChanged += state => Post(() => UpdateTooltip(state));
        UpdateTooltip(_session.Current);
#if MEASURE
        Measure.Run(() => Flyout, OpenSettings, Quit);
#else
        if (!_startHidden)
        {
            Flyout.Open();
        }
#endif
    }

    private void UpdateTooltip(PodState state) => _tray.SetTooltip(TrayText.Tooltip(state));

    private void OpenSettings()
    {
        if (_settings is null)
        {
            _settings = new SettingsWindow(_session, _store);
            _settings.Closed += (_, _) => _settings = null;
        }

        _settings.Activate();
        WindowHelper.BringToFront(WinRT.Interop.WindowNative.GetWindowHandle(_settings));
    }

    // Program disposes the tray icon and the session once the message loop ends.
    private void Quit() => Exit();
}
