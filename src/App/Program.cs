using AirpodController.Contracts.Testing;
using AirpodController.Platform.Interop;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace AirpodController.App;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // The tray comes first so it is usable before XAML has loaded anything.
        using TrayIcon tray = new("AirpodController");
#if MEASURE
        Measure.TrayShown(tray.IsVisible);
#endif

        // Phase 2 replaces the simulator with the real session.
        FakePodSession session = new();
        _ = session.StartAsync(CancellationToken.None);

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(callbackParams =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new App(tray, session);
        });
    }
}
