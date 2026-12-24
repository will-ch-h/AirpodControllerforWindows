using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace AirpodController.App.Flyout;

public sealed partial class BatteryView : UserControl
{
    public BatteryView() => InitializeComponent();

    internal void Show(BatteryItem? item)
    {
        Visibility = item is null ? Visibility.Collapsed : Visibility.Visible;
        if (item is null)
        {
            return;
        }

        Ring.Value = item.Level.Percent ?? 0;
        Level.Text = item.Text;
        Bolt.Visibility = item.Level.Charging ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(this, item.Spoken);
        ToolTipService.SetToolTip(this, item.Spoken);
        VisualStateManager.GoToState(this, item.Band.ToString(), useTransitions: false);
    }
}
