using System.Security;
using Microsoft.Win32;

namespace AirpodController.Platform.Taskbar;

public enum IconPlace
{
    /// <summary>Windows has no record of the icon, which also is so on Windows 11 before version 22H2.</summary>
    Unknown,

    Taskbar,

    /// <summary>Behind the arrow.</summary>
    Hidden,
}

/// <summary>Asks for the tray icon to be on the taskbar itself instead of behind the arrow.</summary>
/// <remarks>
/// Windows has no documented way to ask. This sets the value behind the switch in Settings > Personalization >
/// Taskbar > Other system tray icons, for this app's own icon only. Windows leaves the value out until somebody
/// chooses, so an existing value is the user's choice and is never changed.
/// </remarks>
public sealed class TaskbarSpot(string root, string executable)
{
    private const string PathValue = "ExecutablePath";
    private const string OnTaskbarValue = "IsPromoted";

    // Windows writes paths under Program Files with the folder's id in front.
    private const string ProgramFilesId = "{6D809377-6AF0-444B-8957-A3773F02200E}";

    public TaskbarSpot()
        : this(
            @"Control Panel\NotifyIconSettings",
            Environment.ProcessPath ?? throw new InvalidOperationException("No process path."))
    {
    }

    /// <summary>Asks if nobody has chosen yet, and says where the icon is. The icon must have been shown before.</summary>
    public IconPlace Request()
    {
        try
        {
            using RegistryKey? icons = Registry.CurrentUser.OpenSubKey(root);
            foreach (string name in icons?.GetSubKeyNames() ?? [])
            {
                using RegistryKey? icon = icons!.OpenSubKey(name);
                if (icon?.GetValue(PathValue) is not string path || !IsOurs(path))
                {
                    continue;
                }

                if (icon.GetValue(OnTaskbarValue) is { } chosen)
                {
                    return chosen is 0 ? IconPlace.Hidden : IconPlace.Taskbar;
                }

                using RegistryKey? writable = icons.OpenSubKey(name, writable: true);
                writable?.SetValue(OnTaskbarValue, 1, RegistryValueKind.DWord);
                return writable is null ? IconPlace.Hidden : IconPlace.Taskbar;
            }

            return IconPlace.Unknown;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException)
        {
            return IconPlace.Unknown;
        }
    }

    private bool IsOurs(string path)
    {
        if (path.StartsWith(ProgramFilesId, StringComparison.OrdinalIgnoreCase))
        {
            path = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + path[ProgramFilesId.Length..];
        }

        return path.Equals(executable, StringComparison.OrdinalIgnoreCase);
    }
}
