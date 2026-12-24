using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace AirpodController.App.Flyout;

public sealed partial class BatteryView : UserControl
{
    public BatteryView() => InitializeComponent();

    internal void Show(BatteryItem item)
    {
        Ring.Value = item.Level.Percent ?? 0;
        Level.Text = item.Text;
        Label.Text = item.Label;
        Detail.Text = item.Detail;
        Bolt.Visibility = item.Level.Charging ? Visibility.Visible : Visibility.Collapsed;
        Gauge.Opacity = item.IsDimmed ? 0.5 : 1;
        AutomationProperties.SetName(this, item.Spoken);
        VisualStateManager.GoToState(this, item.Band.ToString(), useTransitions: false);
    }
}
