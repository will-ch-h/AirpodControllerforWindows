using System.Security;
using Microsoft.Win32;

namespace AirpodController.Platform.Autostart;

public enum AutostartResult
{
    Done,

    /// <summary>Turned off in Task Manager or Windows Settings. Only the user may undo that, there.</summary>
    BlockedByUser,

    Failed,
}

/// <summary>Starts the app when the user signs in, through their own Run key.</summary>
/// <remarks>Ported from autostartmanager.hpp. The path is always quoted.</remarks>
public sealed class Autostart(string root, string executable)
{
    private const string ValueName = "AirpodController";
    private const string WindowsRoot = @"Software\Microsoft\Windows\CurrentVersion";

    private readonly string _run = root + @"\Run";
    private readonly string _approved = root + @"\Explorer\StartupApproved\Run";
    private readonly string _command = $"\"{executable}\" --hide";

    public Autostart()
        : this(WindowsRoot, Environment.ProcessPath ?? throw new InvalidOperationException("No process path."))
    {
    }

    /// <summary>What will really happen at sign-in.</summary>
    public bool IsEnabled => Try(() => HasEntry() && !IsBlocked(), false);

    public AutostartResult Set(bool enabled) => Try(
        () =>
        {
            if (!enabled)
            {
                using RegistryKey? run = Registry.CurrentUser.OpenSubKey(_run, writable: true);
                run?.DeleteValue(ValueName, throwOnMissingValue: false);
                return AutostartResult.Done;
            }

            Write();
            return IsBlocked() ? AutostartResult.BlockedByUser : AutostartResult.Done;
        },
        AutostartResult.Failed);

    /// <summary>Corrects an entry left behind when the app was moved. Never adds one.</summary>
    public void Repair() => Try(
        () =>
        {
            using RegistryKey? run = Registry.CurrentUser.OpenSubKey(_run);
            if (run?.GetValue(ValueName) is string old && old != _command)
            {
                Write();
            }

            return true;
        },
        false);

    private static T Try<T>(Func<T> action, T failed)
    {
        try
        {
            return action();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException)
        {
            return failed;
        }
    }

    private void Write()
    {
        using RegistryKey run = Registry.CurrentUser.CreateSubKey(_run);
        run.SetValue(ValueName, _command, RegistryValueKind.String);
    }

    private bool HasEntry()
    {
        using RegistryKey? run = Registry.CurrentUser.OpenSubKey(_run);
        return run?.GetValue(ValueName) is string;
    }

    // Task Manager keeps its switch here. An odd first byte means off.
    private bool IsBlocked()
    {
        using RegistryKey? approved = Registry.CurrentUser.OpenSubKey(_approved);
        return approved?.GetValue(ValueName) is byte[] { Length: > 0 } state && (state[0] & 1) != 0;
    }
}
