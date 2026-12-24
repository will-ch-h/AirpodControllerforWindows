using System.Diagnostics;
using AirpodController.Contracts;
using AirpodController.Platform.Interop;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.Graphics;

namespace AirpodController.App.Flyout;

public sealed partial class FlyoutWindow : Window
{
    private const int WidthDip = 360;
    private const int MarginDip = 12;

    // Clicking the tray icon first takes focus, which hides the flyout, and then reports the click.
    private static readonly TimeSpan ReopenGuard = TimeSpan.FromMilliseconds(300);

    private readonly FlyoutModel _model;
    private readonly TrayIcon _tray;
    private readonly Action _openSettings;
    private readonly BatteryView[] _batteries;
    private ListeningMode[] _modes = [];
    private long _hiddenAt;
    private bool _rendering;

    public FlyoutWindow(IPodSession session, TrayIcon tray, Action openSettings)
    {
        _tray = tray;
        _openSettings = openSettings;
        InitializeComponent();
        Title = "AirPods";
        _batteries = [Battery0, Battery1, Battery2];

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

        _model = new FlyoutModel(session, action => DispatcherQueue.TryEnqueue(() => action()));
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

    /// <summary>Sizes the window to its content and puts it by the tray icon, inside the work area.</summary>
    private void Place()
    {
        RectInt32 icon = _tray.GetBounds() is { } b ? new(b.X, b.Y, b.Width, b.Height) : default;
        PointInt32 anchor = new(icon.X + (icon.Width / 2), icon.Y + (icon.Height / 2));
        DisplayArea display = icon.Width > 0
            ? DisplayArea.GetFromPoint(anchor, DisplayAreaFallback.Nearest)
            : DisplayArea.Primary;
        RectInt32 area = display.WorkArea;
        double scale = WindowHelper.GetDpiAt(area.X + (area.Width / 2), area.Y + (area.Height / 2)) / 96.0;

        int margin = (int)Math.Round(MarginDip * scale);
        int width = (int)Math.Round(WidthDip * scale);
        Panel.Measure(new(WidthDip, double.PositiveInfinity));
        int height = Math.Min((int)Math.Ceiling(Panel.DesiredSize.Height * scale) + 2, area.Height - (2 * margin));

        int left = area.X + margin;
        int right = area.X + area.Width - width - margin;
        int top = area.Y + margin;
        int bottom = area.Y + area.Height - height - margin;

        // The icon sits outside the work area on the taskbar's side. In the overflow panel it is inside, and
        // the bottom edge is right then too.
        int x = icon.Width > 0 ? Math.Clamp(anchor.X - (width / 2), left, Math.Max(left, right)) : right;
        int y = icon.Width > 0 && anchor.Y < area.Y ? top : bottom;
        AppWindow.MoveAndResize(new(x, y, width, height));
    }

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

            Batteries.Visibility = ShowIf(view.Batteries.Count > 0);
            for (int i = 0; i < _batteries.Length; i++)
            {
                _batteries[i].Visibility = ShowIf(i < view.Batteries.Count);
                if (i < view.Batteries.Count)
                {
                    _batteries[i].Show(view.Batteries[i]);
                }
            }

            // A single battery belongs in the middle.
            Grid.SetColumn(Battery0, view.Batteries.Count == 1 ? 1 : 0);

            ShowModes(view);
            AdaptiveLevel.Visibility = ShowIf(view.AdaptiveLevel is not null);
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

    private void ShowModes(FlyoutView view)
    {
        ModeSection.Visibility = ShowIf(view.Modes.Count > 0);
        if (view.Modes.Count == 0)
        {
            return;
        }

        if (!_modes.SequenceEqual(view.Modes))
        {
            _modes = [.. view.Modes];
            Modes.Items.Clear();
            foreach (ListeningMode mode in _modes)
            {
                Modes.Items.Add(ModeName(mode));
            }
        }

        Modes.SelectedIndex = Array.IndexOf(_modes, view.SelectedMode);
    }

    private static string ModeName(ListeningMode mode) => mode switch
    {
        ListeningMode.NoiseCancellation => "Noise cancellation",
        ListeningMode.Transparency => "Transparency",
        ListeningMode.Adaptive => "Adaptive",
        _ => "Off",
    };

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

    private async void OnModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_rendering && Modes.SelectedIndex >= 0)
        {
            await _model.SelectModeAsync(_modes[Modes.SelectedIndex]);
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
