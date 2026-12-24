#if MEASURE
using System.Diagnostics;
using System.Globalization;
using AirpodController.App.Flyout;
using Microsoft.UI.Xaml.Media;

namespace AirpodController.App;

/// <summary>Times one run, writes key=value lines to the file named by AIRPOD_MEASURE, then exits.</summary>
internal static class Measure
{
    private static readonly List<string> s_lines = [];
    private static long s_trayShown;

    public static void TrayShown(bool visible)
    {
        Add("tray_ms", (DateTime.Now - Process.GetCurrentProcess().StartTime).TotalMilliseconds);
        Add("tray_visible", visible ? 1 : 0);
        AddMemory("tray_only_mb");
        s_trayShown = Stopwatch.GetTimestamp();
    }

    public static void Failed(Exception exception)
    {
        if (Environment.GetEnvironmentVariable("AIRPOD_MEASURE") is { } path)
        {
            s_lines.Add($"error={exception}");
            File.WriteAllLines(path, s_lines);
        }
    }

    public static async void Run(Func<FlyoutWindow> flyout, Action openSettings, Action exit)
    {
        if (Environment.GetEnvironmentVariable("AIRPOD_SCENARIO") is not null)
        {
            // The popup appears by itself.
            if (Environment.GetEnvironmentVariable("AIRPOD_PAGE") == "popup")
            {
                return;
            }

            // Give the script time to finish, then leave the flyout on screen to be looked at.
            await Task.Delay(2500);
            if (Environment.GetEnvironmentVariable("AIRPOD_PAGE") == "settings")
            {
                openSettings();
            }
            else
            {
                flyout().Open();
            }

            return;
        }

        // Runs behind the tray icon, which is already usable.
        Add("xaml_start_ms", Stopwatch.GetElapsedTime(s_trayShown).TotalMilliseconds);
        await Task.Delay(1500);
        AddMemory("never_opened_mb");
        Add("first_open_ms", await OpenAsync(flyout));
        await Task.Delay(500);

        for (int i = 0; i < 3; i++)
        {
            flyout().Toggle();
            await Task.Delay(300);
            Add("warm_open_ms", await OpenAsync(flyout));
            await Task.Delay(300);
        }

        flyout().Toggle();
        await Task.Delay(1500);
        AddMemory("hidden_again_mb");

        int idle = int.Parse(Environment.GetEnvironmentVariable("AIRPOD_IDLE_S") ?? "0", CultureInfo.InvariantCulture);
        if (idle > 0)
        {
            TimeSpan before = Process.GetCurrentProcess().TotalProcessorTime;
            await Task.Delay(TimeSpan.FromSeconds(idle));
            double used = (Process.GetCurrentProcess().TotalProcessorTime - before).TotalSeconds;
            Add("idle_cpu_percent_of_one_core", used / idle * 100);
        }

        if (Environment.GetEnvironmentVariable("AIRPOD_MEASURE") is { } path)
        {
            await File.WriteAllLinesAsync(path, s_lines);
        }

        exit();
    }

    // From the click to the second frame callback: the first frame has then been handed to the compositor.
    private static async Task<double> OpenAsync(Func<FlyoutWindow> flyout)
    {
        TaskCompletionSource done = new();
        int frames = 0;
        void OnRendering(object? sender, object e)
        {
            if (++frames == 2)
            {
                CompositionTarget.Rendering -= OnRendering;
                done.SetResult();
            }
        }

        long start = Stopwatch.GetTimestamp();
        flyout().Toggle();
        CompositionTarget.Rendering += OnRendering;
        await done.Task;
        return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    private static void AddMemory(string key) =>
        Add(key, Process.GetCurrentProcess().PrivateMemorySize64 / (1024.0 * 1024));

    private static void Add(string key, double value) =>
        s_lines.Add(string.Create(CultureInfo.InvariantCulture, $"{key}={value:F2}"));
}
#endif
