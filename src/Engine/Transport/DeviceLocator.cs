using System.Text.RegularExpressions;

namespace AirpodController.Engine.Transport;

/// <summary>Finds AirPods through the driver's device interface.</summary>
/// <remarks>Ported from winl2capsocket.cpp:35-99, with the container id added.</remarks>
internal sealed partial class DeviceLocator(IDeviceInterfaces interfaces)
{
    /// <summary>Null if Windows could not say, which is not the same as nothing being there.</summary>
    public IReadOnlyList<string>? ListPresent() => interfaces.ListPresent()?.Where(IsPodPath).ToList();

    public PodDevice Describe(string path) => new(path, interfaces.FindContainerId(path));

    /// <summary>
    /// Accepts only a local device path that embeds a Bluetooth address, for example
    /// <c>\\?\bthenum#...&amp;0&amp;001122334455_c00000000#{...}</c>.
    /// </summary>
    internal static bool IsPodPath(string path) =>
        path.StartsWith(@"\\?\", StringComparison.Ordinal) && Address().IsMatch(path);

    [GeneratedRegex("&[0-9a-f]{12}_c", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Address();
}
