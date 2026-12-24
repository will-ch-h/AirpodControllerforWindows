using System.Globalization;
using AirpodController.Contracts;
using AirpodController.Protocol;

namespace AirpodController.Probe;

/// <param name="Command">The setting to send, or null to only watch.</param>
/// <param name="Limit">When to stop, or null to run until Ctrl+C.</param>
internal sealed record Options(byte[]? Command, TimeSpan? Limit)
{
    public const string Help = """
        Shows what connected AirPods report. Quit the old LibrePods app first.

        Usage: AirpodController.Probe <action> [--seconds N]

          watch                                       print messages; changes no settings
          mode off | anc | transparency | adaptive    set the listening mode
          level 0-100                                 set the adaptive level
          awareness on | off                          set Conversation Awareness
          onebud on | off                             set noise cancellation with one AirPod

        watch runs until Ctrl+C or the time limit. The others send one setting, wait for the AirPods to report
        it back, and stop; their time limit is 30 seconds unless given. Every action sends the start-up messages
        that make the AirPods report. With no action, only this text is shown and nothing is contacted.

        Output never contains names, addresses, serial numbers, keys or raw data.
        """;

    private const int MaxSeconds = 24 * 60 * 60;
    private static readonly TimeSpan CommandLimit = TimeSpan.FromSeconds(30);

    /// <summary>Null if the arguments are not understood.</summary>
    public static Options? Parse(string[] args)
    {
        TimeSpan? limit = null;
        if (args is [.. string[] rest, "--seconds", string text])
        {
            if (!TryNumber(text, out int seconds) || seconds is < 1 or > MaxSeconds)
            {
                return null;
            }

            limit = TimeSpan.FromSeconds(seconds);
            args = rest;
        }

        if (args is ["watch"])
        {
            return new Options(null, limit);
        }

        byte[]? command = args switch
        {
            ["mode", string name] when Commands.TrySetMode(ParseMode(name), out byte[]? packet) => packet,
            ["level", string value] when TryNumber(value, out int level)
                && Commands.TrySetAdaptiveLevel(level, out byte[]? packet) => packet,
            ["awareness", "on" or "off"] => Commands.SetConversationAwareness(args[1] == "on"),
            ["onebud", "on" or "off"] => Commands.SetOneBudAnc(args[1] == "on"),
            _ => null,
        };
        return command is null ? null : new Options(command, limit ?? CommandLimit);
    }

    private static bool TryNumber(string text, out int value) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);

    private static ListeningMode ParseMode(string name) => name switch
    {
        "off" => ListeningMode.Off,
        "anc" => ListeningMode.NoiseCancellation,
        "transparency" => ListeningMode.Transparency,
        "adaptive" => ListeningMode.Adaptive,
        _ => ListeningMode.Unknown,
    };
}
