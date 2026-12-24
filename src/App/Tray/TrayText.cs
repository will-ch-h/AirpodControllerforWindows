using System.Globalization;
using AirpodController.Contracts;

namespace AirpodController.App.Tray;

/// <summary>Builds the tray tooltip. Ported from deviceinfo.hpp:237-248.</summary>
public static class TrayText
{
    /// <summary>What the shell shows, not counting the terminator.</summary>
    public const int MaxLength = 127;

    private const int MaxNameLength = 40;

    public static string Tooltip(PodState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        string name = CleanName(state.Name);
        bool live = state.Link == LinkState.Connected || state.Source == StateSource.BleBroadcast;
        return $"{name}\n{(live ? Battery(state) : Link(state.Link))}";
    }

    /// <summary>The name comes from the remote device, so control characters are dropped and length is limited.</summary>
    public static string CleanName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "AirPods";
        }

        string clean = string.Concat(name.EnumerateRunes().Where(IsPrintable)).Trim();
        if (clean.Length == 0)
        {
            return "AirPods";
        }

        // Cut between user-visible characters, never inside an emoji.
        TextElementEnumerator elements = StringInfo.GetTextElementEnumerator(clean);
        int end = 0;
        while (elements.MoveNext() && elements.ElementIndex + elements.GetTextElement().Length <= MaxNameLength)
        {
            end = elements.ElementIndex + elements.GetTextElement().Length;
        }

        // One "character" can be a huge pile of combining marks, which leaves nothing that fits.
        if (end == 0)
        {
            return "AirPods";
        }

        return end == clean.Length ? clean : clean[..end] + "…";
    }

    // Format covers bidirectional overrides, which could reorder the text around the name. The zero-width
    // joiner is also Format but holds emoji together.
    private static bool IsPrintable(System.Text.Rune rune) =>
        rune.Value == 0x200D
        || System.Text.Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);

    private static string Battery(PodState state) =>
        state.Model is PodModel.AirPodsMaxLightning or PodModel.AirPodsMaxUsbC
            ? $"Battery {Percent(state.Headset)}"
            : $"Left {Percent(state.Left)}, right {Percent(state.Right)}, case {Percent(state.Case)}";

    private static string Percent(BatteryLevel level) =>
        level.Percent is { } value ? string.Create(CultureInfo.CurrentCulture, $"{value}%") : "--";

    private static string Link(LinkState link) => link switch
    {
        LinkState.NoDriver => "Driver not installed",
        LinkState.Connecting => "Connecting",
        _ => "Not connected",
    };
}
