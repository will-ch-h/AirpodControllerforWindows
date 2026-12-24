using AirpodController.Contracts;

namespace AirpodController.Protocol;

public sealed record ModeMessage(ListeningMode Mode) : IPodMessage;

/// <param name="Level">0 to 100.</param>
public sealed record AdaptiveLevelMessage(int Level) : IPodMessage;

public sealed record ConversationAwarenessMessage(bool Enabled) : IPodMessage;

public sealed record OneBudAncMessage(bool Enabled) : IPodMessage;

/// <summary>Settings, which use the same layout in both directions: header, id, four data bytes.</summary>
/// <remarks>Ported from BasicControlCommand.hpp:4-56, airpods_packets.h:15-59, 84-90, 157-165 and main.cpp:734-778.</remarks>
internal static class ControlCommand
{
    private const ushort Opcode = 0x0009;
    private const int IdOffset = 6;
    private const int ValueOffset = 7;
    private const int EncodedLength = 11;

    private const byte ModeId = 0x0D;
    private const byte OneBudAncId = 0x1B;
    private const byte ConversationAwarenessId = 0x28;
    private const byte AdaptiveLevelId = 0x2E;

    private const byte On = 0x01;
    private const byte Off = 0x02;

    public static ReadOnlySpan<byte> Header => [0x04, 0x00, 0x04, 0x00, 0x09, 0x00];

    /// <summary>Null if the setting is one we use but the packet is short or the value is out of range.</summary>
    public static IPodMessage? Parse(ReadOnlySpan<byte> packet)
    {
        if (packet.Length <= ValueOffset || !packet.StartsWith(Header))
        {
            return null;
        }

        byte value = packet[ValueOffset];
        return packet[IdOffset] switch
        {
            ModeId => ParseMode(value) is { } mode ? new ModeMessage(mode) : null,
            AdaptiveLevelId => value <= 100 ? new AdaptiveLevelMessage(value) : null,
            ConversationAwarenessId => ParseSwitch(value) is { } on ? new ConversationAwarenessMessage(on) : null,
            OneBudAncId => ParseSwitch(value) is { } on ? new OneBudAncMessage(on) : null,
            _ => new UnknownMessage(Opcode, packet.Length),
        };
    }

    public static byte[]? EncodeMode(ListeningMode mode) => mode switch
    {
        ListeningMode.Off => Encode(ModeId, 0x01),
        ListeningMode.NoiseCancellation => Encode(ModeId, 0x02),
        ListeningMode.Transparency => Encode(ModeId, 0x03),
        ListeningMode.Adaptive => Encode(ModeId, 0x04),
        _ => null,
    };

    public static byte[]? EncodeAdaptiveLevel(int level) =>
        level is >= 0 and <= 100 ? Encode(AdaptiveLevelId, (byte)level) : null;

    public static byte[] EncodeConversationAwareness(bool enabled) =>
        Encode(ConversationAwarenessId, enabled ? On : Off);

    public static byte[] EncodeOneBudAnc(bool enabled) => Encode(OneBudAncId, enabled ? On : Off);

    private static ListeningMode? ParseMode(byte value) => value switch
    {
        0x01 => ListeningMode.Off,
        0x02 => ListeningMode.NoiseCancellation,
        0x03 => ListeningMode.Transparency,
        0x04 => ListeningMode.Adaptive,
        _ => null,
    };

    private static bool? ParseSwitch(byte value) => value switch
    {
        On => true,
        Off => false,
        _ => null,
    };

    private static byte[] Encode(byte id, byte value)
    {
        byte[] packet = new byte[EncodedLength];
        Header.CopyTo(packet);
        packet[IdOffset] = id;
        packet[ValueOffset] = value;
        return packet;
    }
}
