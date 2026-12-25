using AirpodController.App.Flyout;
using AirpodController.App.Popup;
using AirpodController.App.Settings;
using AirpodController.App.Tray;
using AirpodController.Contracts;
using AirpodController.Platform.Autostart;
using AirpodController.Platform.Interop;
using AirpodController.Platform.Settings;
using AirpodController.Platform.Taskbar;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace AirpodController.App;

public sealed partial class App : Application
{
    private readonly TrayIcon _tray;
    private readonly IPodSession _session;
    private readonly SettingsStore _store;
    private readonly Autostart _autostart = new();
    private readonly PopupPolicy _popupPolicy = new(TimeProvider.System);
    private readonly bool _startHidden;
    private FlyoutWindow? _flyout;
    private FlyoutModel? _model;
    private PopupWindow? _popup;
    private SettingsWindow? _settings;
    private TrayMenu? _menu;

    /// <summary>What the tray icon shows, or will once loaded. Null for the usual glyph.</summary>
    private PodImages? _trayImages;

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
    private FlyoutWindow Flyout
    {
        get
        {
            _popup?.Dismiss();
            return _flyout ??= new FlyoutWindow(_model!, _tray, _store, OpenSettings);
        }
    }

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

        _session.StateChanged += state => Post(() => OnState(state));
        _store.Changed += _ => Post(UpdateTrayPicture);
        _tray.SizeChanged += () =>
        {
            _trayImages = null;
            UpdateTrayPicture();
        };
        OnState(_session.Current);
        _ = SyncAutostartAsync();
#if MEASURE
        if (Environment.GetEnvironmentVariable("AIRPOD_TASKBAR") is not null)
#endif
        _ = KeepOnTaskbarAsync();
#if MEASURE
        Measure.Run(() => Flyout, OpenSettings, Quit);
#else
        if (!_startHidden)
        {
            Flyout.Open();
        }
#endif
    }

    private void OnState(PodState state)
    {
        _tray.SetTooltip(TrayText.Tooltip(state));
        UpdateTrayPicture();

        // Asked first, so a connection that is not announced now is not announced late either.
        bool connected = _popupPolicy.IsDue(state);
        bool usedElsewhere = _popupPolicy.IsUsedElsewhereDue(state);
        if ((connected || usedElsewhere) && _store.Current.ShowConnectPopup
            && _flyout?.AppWindow.IsVisible != true && Interruptions.AreWelcome()
            && _model!.View is { Device: { } device } view)
        {
            _popup ??= new PopupWindow(_model, _tray, _store);
            if (connected)
            {
                _popup.ShowConnected(view.Title, device);
            }
            else
            {
                _popup.ShowUsedElsewhere(view.Title, device);
            }
        }
    }

    private async void UpdateTrayPicture()
    {
        PodState state = _session.Current;

        // The model arrives with the name, just after connecting. Without this, the wrong AirPods would flash by.
        bool known = state.Model != PodModel.Unknown || state.Name is not null;
        PodImages? wanted = _store.Current.ShowPodsInTray && state.Link == LinkState.Connected && known
            ? PodImages.For(state.Model) : null;
        if (wanted == _trayImages)
        {
            return;
        }

        _trayImages = wanted;
        uint[]? picture = wanted is null ? null : await TrayPicture.LoadAsync(wanted, TrayIcon.IconSize);
        if (wanted == _trayImages)
        {
            _tray.SetPicture(picture);
        }
    }

    // Windows has the last word, because the user can also change this in Task Manager.
    private async Task SyncAutostartAsync()
    {
        try
        {
            bool enabled = await Task.Run(() =>
            {
                _autostart.Repair();
                return _autostart.IsEnabled;
            });
            await _store.SaveAsync(_store.Current with { StartWithWindows = enabled }, CancellationToken.None);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Settings shows the saved value until this works.
        }
    }

    /// <summary>If the icon cannot be put on the taskbar, says once how the user can do it.</summary>
    private async Task KeepOnTaskbarAsync()
    {
        TaskbarSpot spot = new();
        IconPlace place = IconPlace.Unknown;

        // Windows records a new icon shortly after it is first shown, and does not say when.
        foreach (int seconds in (int[])[3, 12])
        {
            await Task.Delay(TimeSpan.FromSeconds(seconds));
            place = await Task.Run(spot.Request);
            if (place != IconPlace.Unknown)
            {
                break;
            }
        }

        if (place != IconPlace.Taskbar && await Task.Run(IsFirstTaskbarHint))
        {
            _tray.NotificationSelected += async () => await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:taskbar"));
            _tray.Notify(
                "Keep AirPods in view",
                "The icon is behind the arrow on the taskbar. Select this to open Windows Settings, then turn on "
                + "AirPods Controller under Other system tray icons.");
        }
    }

    // An empty file remembers that the hint was shown.
    private static bool IsFirstTaskbarHint()
    {
        try
        {
            string folder = Path.GetDirectoryName(SettingsStore.DefaultPath)!;
            Directory.CreateDirectory(folder);
            using FileStream marker = new(Path.Combine(folder, "taskbar-hint-shown"), FileMode.CreateNew);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void OpenSettings()
    {
        if (_settings is null)
        {
            _settings = new SettingsWindow(_session, _store, _autostart);
            _settings.Closed += (_, _) => _settings = null;
        }

        _settings.Activate();
        WindowHelper.BringToFront(WinRT.Interop.WindowNative.GetWindowHandle(_settings));
    }

    // Program disposes the tray icon and the session once the message loop ends.
    private void Quit() => Exit();
}
