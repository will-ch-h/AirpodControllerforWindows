using AirpodController.Contracts;
using AirpodController.Platform.Interop;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace AirpodController.App.Tray;

/// <summary>Shows the tray menu as a stock WinUI menu, so it follows theme, contrast and text size by itself.</summary>
/// <remarks>A flyout needs a window to belong to, so this owns an empty, transparent one under the pointer.</remarks>
internal sealed class TrayMenu
{
    private readonly IPodSession _session;
    private readonly TrayMenuActions _actions;
    private readonly Window _host = new();
    private readonly Grid _root = new();
    private MenuFlyout? _open;

    public TrayMenu(IPodSession session, TrayMenuActions actions)
    {
        _session = session;
        _actions = actions;
        _host.Content = _root;

        OverlappedPresenter presenter = OverlappedPresenter.Create();
        presenter.IsResizable = false;
        presenter.IsAlwaysOnTop = true;
        presenter.SetBorderAndTitleBar(hasBorder: false, hasTitleBar: false);
        _host.AppWindow.SetPresenter(presenter);
        _host.AppWindow.IsShownInSwitchers = false;
        WindowHelper.MakeTransparent(WinRT.Interop.WindowNative.GetWindowHandle(_host));
    }

    public void Show(int x, int y)
    {
        _open?.Hide();
        MenuFlyout menu = new() { ShouldConstrainToRootBounds = false };
        foreach (IReadOnlyList<TrayMenuItem> group in TrayMenuModel.Build(_session, _actions))
        {
            if (menu.Items.Count > 0 && group.Count > 0)
            {
                menu.Items.Add(new MenuFlyoutSeparator());
            }

            foreach (TrayMenuItem item in group)
            {
                menu.Items.Add(Create(item));
            }
        }

        menu.Closed += (_, _) =>
        {
            if (_open == menu)
            {
                _open = null;
                _host.AppWindow.Hide();
            }
        };

        _open = menu;
        _host.AppWindow.MoveAndResize(new(x, y, 1, 1));
        _host.Activate();

        // Without focus the menu would not close when the user clicks elsewhere.
        WindowHelper.BringToFront(WinRT.Interop.WindowNative.GetWindowHandle(_host));

        // On the first use the window has not loaded yet, and a menu shown before that never appears.
        if (_root.IsLoaded)
        {
            ShowMenu();
        }
        else
        {
            _root.Loaded += OnLoaded;
        }

        void OnLoaded(object sender, RoutedEventArgs e)
        {
            _root.Loaded -= OnLoaded;
            if (_open == menu)
            {
                ShowMenu();
            }
        }

        void ShowMenu() =>
            menu.ShowAt(_root, new FlyoutShowOptions { Placement = FlyoutPlacementMode.TopEdgeAlignedLeft });
    }

    private static MenuFlyoutItem Create(TrayMenuItem item)
    {
        MenuFlyoutItem view = item switch
        {
            { IsRadio: true } => new RadioMenuFlyoutItem { IsChecked = item.IsChecked == true },
            { IsChecked: { } isChecked } => new ToggleMenuFlyoutItem { IsChecked = isChecked },
            _ => new MenuFlyoutItem(),
        };
        view.Text = item.Text;
        view.IsEnabled = item.IsEnabled;
        view.Click += async (_, _) => await item.Invoke();
        return view;
    }
}
