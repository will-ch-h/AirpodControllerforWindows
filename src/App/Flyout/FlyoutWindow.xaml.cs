using System.Diagnostics;
using AirpodController.App.Tray;
using AirpodController.Contracts;
using AirpodController.Platform.Interop;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System;

namespace AirpodController.App.Flyout;

public sealed partial class FlyoutWindow : Window
{
    private const int WidthDip = 336;

    // Clicking the tray icon first takes focus, which hides the flyout, and then reports the click.
    private static readonly TimeSpan ReopenGuard = TimeSpan.FromMilliseconds(300);

    private readonly FlyoutModel _model;
    private readonly TrayIcon _tray;
    private readonly Action _openSettings;
    private readonly (RadioButton Button, ListeningMode Mode)[] _segments;
    private PodImages? _images;
    private long _hiddenAt;
    private bool _rendering;

    internal FlyoutWindow(FlyoutModel model, TrayIcon tray, ISettingsStore settings, Action openSettings)
    {
        _tray = tray;
        _openSettings = openSettings;
        InitializeComponent();
        Title = "AirPods";
        Transparency.Attach(this, Root, settings, "SolidPopupStyle", () => new DesktopAcrylicBackdrop());
        _segments =
        [
            (ModeOff, ListeningMode.Off),
            (ModeTransparency, ListeningMode.Transparency),
            (ModeAdaptive, ListeningMode.Adaptive),
            (ModeNoiseCancellation, ListeningMode.NoiseCancellation),
        ];

        // Do not cast AppWindow.Presenter: it throws under Native AOT, and nothing warns about it at build time.
        OverlappedPresenter presenter = OverlappedPresenter.Create();
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
        presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;
        AppWindow.Closing += (_, e) =>
        {
            e.Cancel = true;
            AppWindow.Hide();
        };
        Activated += OnActivated;

        _model = model;
        _model.Changed += Render;
        Render();
    }

    public void Toggle()
    {
        if (AppWindow.IsVisible)
        {
            AppWindow.Hide();
        }
        else if (_hiddenAt == 0 || Stopwatch.GetElapsedTime(_hiddenAt) > ReopenGuard)
        {
            Open();
        }
    }

    public void Open()
    {
        Render();
        Place();
        Activate();
        WindowHelper.BringToFront(WinRT.Interop.WindowNative.GetWindowHandle(this));
    }

    private void Place() => TrayPlacement.Place(AppWindow, _tray, Panel, WidthDip);

    private void Render()
    {
        FlyoutView view = _model.View;
        _rendering = true;
        try
        {
            DeviceName.Text = view.Title;
            Status.Text = view.Status;

            // Keeps its space, so the content does not jump each time a command is sent.
            Busy.Opacity = view.IsBusy ? 1 : 0;
            Busy.IsIndeterminate = view.IsBusy;

            Problem.Message = view.Problem ?? "";
            Problem.IsClosable = view.CanDismissProblem;
            Problem.IsOpen = view.Problem is not null;

            ShowDevice(view.Device);
            ConnectButton.Visibility = ShowIf(view.CanConnect);
            ShowModes(view);
            LevelRow.Visibility = ShowIf(view.AdaptiveLevel is not null);
            AdaptiveLevel.Value = view.AdaptiveLevel ?? AdaptiveLevel.Value;
            AwarenessRow.Visibility = ShowIf(view.ConversationAwareness is not null);
            Awareness.IsOn = view.ConversationAwareness ?? false;
            AwarenessState.Text = Awareness.IsOn ? "On" : "Off";
        }
        finally
        {
            _rendering = false;
        }
    }

    private void ShowDevice(DeviceView? device)
    {
        Device.Visibility = ShowIf(device is not null);
        if (device is null)
        {
            return;
        }

        if (_images != device.Images)
        {
            _images = device.Images;
            LeftPod.Source = Load(_images.Left, LeftPod.Height);
            RightPod.Source = Load(_images.Right, RightPod.Height);
            CaseArt.Source = Load(_images.Case, CaseArt.Height);
        }

        LeftPod.Visibility = ShowIf(!device.IsHeadset);
        CaseArt.Visibility = ShowIf(device.Case is not null);
        CaseColumn.Width = device.Case is null ? new(0) : new(1, GridUnitType.Star);

        LeftPod.Opacity = device.IsLeftDimmed ? 0.4 : 1;
        RightPod.Opacity = device.IsRightDimmed ? 0.4 : 1;
        AutomationProperties.SetName(Pods, device.Placement);
        ToolTipService.SetToolTip(Pods, device.Placement);

        FirstBattery.Show(device.First);
        SecondBattery.Show(device.Second);
        CaseBattery.Show(device.Case);
    }

    /// <summary>Decoded at the size shown, which is sharper than shrinking it later and takes less memory.</summary>
    internal static BitmapImage? Load(string? file, double height) => file is null ? null : new()
    {
        DecodePixelType = DecodePixelType.Logical,
        DecodePixelHeight = (int)height,
        UriSource = new Uri($"ms-appx:///Assets/{file}"),
    };

    private void ShowModes(FlyoutView view)
    {
        ModeSection.Visibility = ShowIf(view.Modes.Count > 0);
        for (int i = 0; i < _segments.Length; i++)
        {
            (RadioButton segment, ListeningMode mode) = _segments[i];
            bool offered = view.Modes.Contains(mode);
            segment.Visibility = ShowIf(offered);
            Modes.ColumnDefinitions[i].Width = offered ? new(1, GridUnitType.Star) : new(0);
            segment.IsChecked = mode == view.SelectedMode;
        }
    }

    private static Visibility ShowIf(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated && AppWindow.IsVisible)
        {
            _hiddenAt = Stopwatch.GetTimestamp();
            AppWindow.Hide();
        }
    }

    private void OnContentSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (AppWindow.IsVisible)
        {
            Place();
        }
    }

    private void OnEscape(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        AppWindow.Hide();
    }

    private void OnProblemClosed(InfoBar sender, object args) => _model.DismissProblem();

    private void OnSettings(object sender, RoutedEventArgs e)
    {
        AppWindow.Hide();
        _openSettings();
    }

    private async void OnConnect(object sender, RoutedEventArgs e) => await _model.ConnectAsync();

    private async void OnModeChecked(object sender, RoutedEventArgs e)
    {
        if (!_rendering)
        {
            await _model.SelectModeAsync(_segments.First(s => ReferenceEquals(s.Button, sender)).Mode);
        }
    }

    // RadioButton handles the arrow keys itself. Home and End are ported from SegmentedControl.qml:114-119.
    private void OnModesKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is VirtualKey.Home or VirtualKey.End)
        {
            IEnumerable<RadioButton> offered = _segments.Select(s => s.Button).Where(b => b.Visibility == Visibility.Visible);
            RadioButton target = e.Key == VirtualKey.Home ? offered.First() : offered.Last();
            target.Focus(FocusState.Keyboard);
            target.IsChecked = true;
            e.Handled = true;
        }
    }

    private async void OnLevelChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_rendering)
        {
            await _model.SetLevelAsync((int)Math.Round(e.NewValue));
        }
    }

    private async void OnAwarenessToggled(object sender, RoutedEventArgs e)
    {
        if (!_rendering)
        {
            await _model.SetAwarenessAsync(Awareness.IsOn);
        }
    }
}
