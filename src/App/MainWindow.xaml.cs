using AirpodController.Contracts;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace AirpodController.App;

public sealed partial class MainWindow : Window
{
    private readonly IPodSession _session;

    public MainWindow(IPodSession session)
    {
        _session = session;
        InitializeComponent();
        Title = "AirpodController";
        ExtendsContentIntoTitleBar = true;

        // Do not cast AppWindow.Presenter: it throws under Native AOT, and nothing warns about it at build time.
        OverlappedPresenter presenter = OverlappedPresenter.Create();
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;

        double scale = (double)GetDpi() / 96;
        AppWindow.Resize(new((int)(360 * scale), (int)(160 * scale)));
        AppWindow.Closing += (_, e) =>
        {
            e.Cancel = true;
            AppWindow.Hide();
        };

        session.StateChanged += state => DispatcherQueue.TryEnqueue(() => Render(state));
        Render(session.Current);
    }

    public void Toggle()
    {
        if (AppWindow.IsVisible)
        {
            AppWindow.Hide();
        }
        else
        {
            Open();
        }
    }

    public void Open()
    {
        Activate();
        Platform.Interop.WindowHelper.BringToFront(WinRT.Interop.WindowNative.GetWindowHandle(this));
    }

    private uint GetDpi() => Platform.Interop.WindowHelper.GetDpi(WinRT.Interop.WindowNative.GetWindowHandle(this));

    private void Render(PodState state)
    {
        DeviceName.Text = Tray.TrayText.CleanName(state.Name);
        Status.Text = $"{state.Link}, left {Percent(state.Left)}, right {Percent(state.Right)}";
    }

    private static string Percent(BatteryLevel level) => level.Percent is { } value ? $"{value}%" : "--";
}
