using AirpodController.Contracts;
#if MEASURE
using AirpodController.Contracts.Testing;
#else
using AirpodController.Engine.Session;
#endif
using AirpodController.Platform.Audio;
using AirpodController.Platform.Interop;
using AirpodController.Platform.Media;
using AirpodController.Platform.Settings;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace AirpodController.App;

internal static class Program
{
    /// <summary>Start with only the tray icon. Used by autostart.</summary>
    private const string HideArgument = "--hide";

    [STAThread]
    private static void Main(string[] args)
    {
        bool startHidden = args.Contains(HideArgument, StringComparer.OrdinalIgnoreCase);

        WinRT.ComWrappersSupport.InitializeComWrappers();
        AppInstance instance = AppInstance.FindOrRegisterForKey("main");
#if !MEASURE
        if (!instance.IsCurrent)
        {
            if (!startHidden)
            {
                HandOver(instance);
            }

            return;
        }
#endif

        // Lets the installer notice that the app is running. Never waited on.
        using Mutex running = new(initiallyOwned: false, "AirpodController.Running");

        // The tray comes first so it is usable before XAML has loaded anything.
        using TrayIcon tray = new("AirPods");
        instance.Activated += (_, _) => tray.RequestOpen();
#if MEASURE
        Measure.TrayShown(tray.IsVisible);
#endif

#if MEASURE
        // Lets a developer look at one simulated state.
        FakePodSession session = new(
            Enum.TryParse(Environment.GetEnvironmentVariable("AIRPOD_SCENARIO"), out FakeScenario scenario)
                ? scenario : FakeScenario.Connect);
#else
        PodSession session = new(TimeProvider.System, Log.None);
#endif
#if MEASURE
        // Keeps a developer's try-outs away from the user's own settings.
        SettingsStore settings = new(
            Environment.GetEnvironmentVariable("AIRPOD_SETTINGS") ?? SettingsStore.DefaultPath, Log.None);
#else
        SettingsStore settings = new(Log.None);
#endif
        PodAudio audio = new(session, settings, TimeProvider.System, Log.None);
        PausePolicy pause = new(
            session, settings, audio.Endpoints, new MediaControl(TimeProvider.System, Log.None), Log.None);
        using PowerEvents power = new(session.NotifySuspending, session.NotifyResumed);
        _ = session.StartAsync(CancellationToken.None);

        Application.Start(callbackParams =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new App(tray, session, settings, startHidden);
        });

        // Bounded, so a stuck device can never keep the process alive after the user quits.
        // Audio goes first, because it may have a volume to give back.
        Task.Run(async () =>
        {
            await audio.DisposeAsync();
            await pause.DisposeAsync();
            await session.DisposeAsync();
        }).Wait(TimeSpan.FromSeconds(2));
    }

    // There is no UI thread to block yet. The redirect runs on the pool because it needs a non-STA thread.
    private static void HandOver(AppInstance first)
    {
        WindowHelper.AllowForeground(first.ProcessId);
        AppActivationArguments activation = AppInstance.GetCurrent().GetActivatedEventArgs();
        Task.Run(async () => await first.RedirectActivationToAsync(activation)).Wait(TimeSpan.FromSeconds(5));
    }
}
