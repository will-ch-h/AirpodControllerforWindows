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

    /// <summary>The 12 digits of the address in a path, or empty. Never log it.</summary>
    internal static ReadOnlySpan<char> AddressIn(string path)
    {
        foreach (ValueMatch match in Address().EnumerateMatches(path))
        {
            return path.AsSpan(match.Index + 1, 12);
        }

        return default;
    }

    [GeneratedRegex("&[0-9a-f]{12}_c", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Address();
}
