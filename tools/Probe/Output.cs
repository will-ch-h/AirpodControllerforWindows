using System.Diagnostics;
using System.Globalization;
using AirpodController.Contracts;
using AirpodController.Protocol;

namespace AirpodController.Probe;

/// <summary>Prints only text that is safe to share: settings, levels, opcodes and lengths.</summary>
internal sealed class Output : Log
{
    private readonly long _start = Stopwatch.GetTimestamp();

    // Which pod the ear message means by "primary". Unknown until a battery message has said.
    private BatteryPart? _primary;

    public void Line(string text) => Console.WriteLine(string.Create(
        CultureInfo.InvariantCulture, $"{Stopwatch.GetElapsedTime(_start).TotalSeconds,7:F2}s  {text}"));

    /// <summary>Call from one thread at a time.</summary>
    public void Message(IPodMessage message)
    {
        if (message is BatteryMessage { Primary: { } primary })
        {
            _primary = primary;
        }

        Line(Describe(message));
    }

    protected override void WriteScrubbed(LogLevel level, string area, string message) =>
        Line($"[{area}] {message}");

    // Lists what may be printed. A type that is not listed shows its kind only, never its content.
    private string Describe(IPodMessage message) => message switch
    {
        HandshakeReply => "Handshake accepted",
        FeaturesReply => "Features accepted",
        BatteryMessage battery => "Battery: " + string.Join(", ", Parts(battery)),
        EarMessage ear => Describe(ear),
        ModeMessage mode => $"Mode: {mode.Mode}",
        AdaptiveLevelMessage level => $"Adaptive level: {level.Level}",
        ConversationAwarenessMessage awareness => $"Conversation Awareness: {OnOff(awareness.Enabled)}",
        OneBudAncMessage oneBud => $"One Bud ANC: {OnOff(oneBud.Enabled)}",
        SpeechMessage speech => $"Speech: {speech.Activity}",
        MetadataMessage metadata => $"Metadata: model {metadata.Model} (name and serials hidden)",
        BleKeysMessage => "BLE keys: not requested, discarded",
        MalformedMessage bad => $"Malformed: opcode 0x{bad.Opcode:X4}, {bad.Length} bytes",
        UnknownMessage { Opcode: { } opcode } other => $"Unknown: opcode 0x{opcode:X4}, {other.Length} bytes",
        UnknownMessage other => $"Unknown: no message header, {other.Length} bytes",
        _ => message.GetType().Name,
    };

    private string Describe(EarMessage ear) => _primary switch
    {
        BatteryPart.Left => $"Ear: left {ear.Primary}, right {ear.Secondary}",
        BatteryPart.Right => $"Ear: left {ear.Secondary}, right {ear.Primary}",
        BatteryPart.Headset => $"Ear: {ear.Primary}",
        _ => $"Ear: primary {ear.Primary}, secondary {ear.Secondary} (sides not known yet)",
    };

    private static IEnumerable<string> Parts(BatteryMessage battery)
    {
        (string Name, BatteryReading? Reading)[] parts =
        [
            ("left", battery.Left),
            ("right", battery.Right),
            ("case", battery.Case),
            ("headset", battery.Headset),
        ];
        foreach ((string name, BatteryReading? reading) in parts)
        {
            if (reading is { } known)
            {
                string level = known.Level.Percent is { } percent
                    ? percent.ToString(CultureInfo.InvariantCulture) + "%"
                    : "level unknown";
                yield return $"{name} {level} {known.Status}";
            }
        }
    }

    private static string OnOff(bool enabled) => enabled ? "on" : "off";
}
