using AirpodController.App.Tray;
using AirpodController.Contracts;
using AirpodController.Engine.Transport;
using AirpodController.Platform.Autostart;
using AirpodController.Platform.Interop;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;

namespace AirpodController.App.Settings;

public sealed partial class SettingsWindow : Window
{
    private const string LicenceText =
        """
        This app is free software under the GNU General Public License, version 3. It comes with no warranty.

        Based on LibrePods by Kavish Devar and contributors, and on its Windows port, both GPL-3.0.
        Driver work by Tblob18, based on Microsoft's Bluetooth sample.

        Uses .NET and the Windows App SDK by Microsoft.

        AirPods is a trademark of Apple Inc. This app is not made or endorsed by Apple.
        """;

    private readonly IPodSession _session;
    private readonly ISettingsStore _store;
    private readonly Autostart _autostart;
    private bool _rendering;
    private bool _oneBudPending;
    private bool _nameEdited;

    internal SettingsWindow(IPodSession session, ISettingsStore store, Autostart autostart)
    {
        _session = session;
        _store = store;
        _autostart = autostart;
        InitializeComponent();
        Title = "AirPods settings";
        Transparency.Attach(this, Root, store, "SolidWindowStyle", () => new MicaBackdrop());
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico"));
        SizeToScreen();

        VersionCard.Description = typeof(SettingsWindow).Assembly.GetName().Version?.ToString(3) ?? "Unknown";
        Licences.Text = LicenceText;

        session.StateChanged += OnStateChanged;
        store.Changed += OnStoreChanged;
        Closed += (_, _) =>
        {
            session.StateChanged -= OnStateChanged;
            store.Changed -= OnStoreChanged;
        };
        RenderDevice();
        RenderSettings();

        // Coming back to this window is when a driver may have been installed or removed.
        Activated += async (_, e) =>
        {
            if (e.WindowActivationState != WindowActivationState.Deactivated)
            {
                await ShowDriverAsync();
            }
        };
    }

    private static string Describe(CommandResult result) => result switch
    {
        CommandResult.NotConnected => "The AirPods aren't connected.",
        CommandResult.Rejected => "The AirPods can't use that value.",
        _ => "The AirPods didn't answer. Try again.",
    };

    private void SizeToScreen()
    {
        double scale = WindowHelper.GetDpi(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        RectInt32 area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int width = Math.Min((int)(760 * scale), area.Width);
        int height = Math.Min((int)(820 * scale), area.Height);
        AppWindow.MoveAndResize(
            new(area.X + ((area.Width - width) / 2), area.Y + ((area.Height - height) / 2), width, height));
    }

    private void OnStateChanged(PodState state) => DispatcherQueue.TryEnqueue(RenderDevice);

    private void OnStoreChanged(AppSettings settings) => DispatcherQueue.TryEnqueue(RenderSettings);

    private void RenderDevice()
    {
        PodState state = _session.Current;
        bool connected = state.Link == LinkState.Connected;
        _rendering = true;
        NameBox.IsEnabled = connected;
        if (!_nameEdited)
        {
            NameBox.Text = state.Name is null ? "" : TrayText.CleanName(state.Name);
        }

        RenameButton.IsEnabled = connected && _nameEdited && !string.IsNullOrWhiteSpace(NameBox.Text);

        // Hidden only when connected AirPods do not report it, such as AirPods Max.
        OneBudCard.Visibility = connected && state.OneBudAnc is null ? Visibility.Collapsed : Visibility.Visible;
        OneBud.IsEnabled = connected && !_oneBudPending;
        if (!_oneBudPending)
        {
            OneBud.IsOn = state.OneBudAnc ?? false;
        }

        _rendering = false;
    }

    private void RenderSettings()
    {
        AppSettings settings = _store.Current;
        _rendering = true;
        Pause.SelectedIndex = (int)settings.Pause;
        Resume.IsOn = settings.ResumeOnInsert;

        // Nothing to resume. The choice itself is kept for when pausing is turned on again.
        ResumeCard.Visibility = settings.Pause == PauseBehavior.Never ? Visibility.Collapsed : Visibility.Visible;
        Duck.IsOn = settings.DuckOnSpeech;
        SwitchOutput.IsOn = settings.SwitchOutputOnConnect;
        Popup.IsOn = settings.ShowConnectPopup;
        Startup.IsOn = settings.StartWithWindows;
        TransparencyChoice.SelectedIndex = (int)settings.Transparency;
        TrayPods.IsOn = settings.ShowPodsInTray;
        _rendering = false;
    }

    private async Task ShowDriverAsync()
    {
        DriverInfo driver = await Task.Run(DriverInfo.Read);
#if MEASURE
        if (_session.Current.Link == LinkState.NoDriver)
        {
            driver = new(DriverCondition.NotInstalled, null);
        }
#endif
        string version = driver.Version ?? "version unknown";
        DriverCard.Description = driver.Condition switch
        {
            DriverCondition.Working => driver.Version ?? "Installed, version unknown",
            DriverCondition.NotWorking => $"Error: not working ({version})",
            DriverCondition.NotInstalled => "Error: not installed",
            _ => "Unknown",
        };
        DriverCard.IsError = driver.Condition is DriverCondition.NotWorking or DriverCondition.NotInstalled;
    }

    private void Show(InfoBarSeverity severity, string message)
    {
        Message.Severity = severity;
        Message.Message = message;
        Message.IsOpen = true;
    }

    private async void OnSettingChanged(object sender, RoutedEventArgs e) => await SaveAsync();

    private async void OnChoiceChanged(object sender, SelectionChangedEventArgs e) => await SaveAsync();

    private async void OnStartupToggled(object sender, RoutedEventArgs e)
    {
        if (_rendering)
        {
            return;
        }

        bool wanted = Startup.IsOn;
        AutostartResult result = await Task.Run(() => _autostart.Set(wanted));
        if (result == AutostartResult.Done)
        {
            await SaveAsync();
            return;
        }

        Show(
            InfoBarSeverity.Warning,
            result == AutostartResult.BlockedByUser
                ? "This app is turned off in Windows. Turn it on in Windows Settings, under Apps > Startup."
                : "Windows didn't allow the change.");
        RenderSettings();
    }

    private async Task SaveAsync()
    {
        if (_rendering)
        {
            return;
        }

        AppSettings settings = new(
            (PauseBehavior)Pause.SelectedIndex,
            Resume.IsOn,
            SwitchOutput.IsOn,
            Duck.IsOn,
            Popup.IsOn,
            Startup.IsOn,
            (TransparencyEffects)TransparencyChoice.SelectedIndex,
            TrayPods.IsOn);
        try
        {
            await _store.SaveAsync(settings, CancellationToken.None);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Show(InfoBarSeverity.Error, "The change couldn't be saved. Check that the disk isn't full.");
        }

        // Also puts the controls back if saving failed.
        RenderSettings();
    }

    private async void OnOneBudToggled(object sender, RoutedEventArgs e)
    {
        if (_rendering || _oneBudPending)
        {
            return;
        }

        _oneBudPending = true;
        OneBud.IsEnabled = false;
        CommandResult result = await _session.SetOneBudAncAsync(OneBud.IsOn, CancellationToken.None);
        _oneBudPending = false;
        if (result is not (CommandResult.Confirmed or CommandResult.SentUnconfirmed))
        {
            Show(InfoBarSeverity.Warning, Describe(result));
        }

        RenderDevice();
    }

    private void OnNameChanged(object sender, TextChangedEventArgs e)
    {
        // TextChanged arrives after the change, when _rendering is already false, so compare instead.
        string shown = _session.Current.Name is { } name ? TrayText.CleanName(name) : "";
        _nameEdited = NameBox.Text != shown;
        RenameButton.IsEnabled = _nameEdited && NameBox.IsEnabled && !string.IsNullOrWhiteSpace(NameBox.Text);
    }

    private async void OnNameKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && RenameButton.IsEnabled)
        {
            e.Handled = true;
            await RenameAsync();
        }
    }

    private async void OnRename(object sender, RoutedEventArgs e) => await RenameAsync();

    private async Task RenameAsync()
    {
        RenameButton.IsEnabled = false;
        CommandResult result = await _session.RenameAsync(NameBox.Text.Trim(), CancellationToken.None);
        if (result is CommandResult.Confirmed or CommandResult.SentUnconfirmed)
        {
            Show(InfoBarSeverity.Success, "New name will take effect next connection.");
        }
        else
        {
            Show(InfoBarSeverity.Warning, Describe(result));
            RenderDevice();
        }
    }
}
