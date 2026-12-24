using System.Buffers.Binary;
using AirpodController.Contracts;

namespace AirpodController.Protocol;

/// <summary>A decoded message from the AirPods. Switch on the type.</summary>
public interface IPodMessage
{
}

/// <summary>Answer to <see cref="Commands.Handshake"/>.</summary>
public sealed record HandshakeReply : IPodMessage;

/// <summary>Answer to <see cref="Commands.SetFeatures"/>.</summary>
public sealed record FeaturesReply : IPodMessage;

public sealed record SpeechMessage(SpeechActivity Activity) : IPodMessage;

/// <summary>Not a message we use. Holds no content, so it is safe to log.</summary>
/// <param name="Opcode">Null if the packet has no message header.</param>
/// <param name="Length">Length of the whole packet in bytes.</param>
public sealed record UnknownMessage(ushort? Opcode, int Length) : IPodMessage;

/// <summary>A message we use, with a body we refuse. Ignore it. Holds no content, so it is safe to log.</summary>
/// <param name="Opcode">The message's opcode.</param>
/// <param name="Length">Length of the whole packet in bytes.</param>
public sealed record MalformedMessage(ushort Opcode, int Length) : IPodMessage;

/// <summary>Decodes messages from the AirPods. Every input is treated as hostile.</summary>
/// <remarks>Ported from airpods_packets.h:231-238 and main.cpp:670-783.</remarks>
public static class Messages
{
    private const int OpcodeOffset = 4;
    private const int OpcodeEnd = 6;

    private static readonly HandshakeReply Handshake = new();
    private static readonly FeaturesReply Features = new();

    private static ReadOnlySpan<byte> HandshakeHeader => [0x01, 0x00, 0x04, 0x00];

    private static ReadOnlySpan<byte> MessageHeader => [0x04, 0x00, 0x04, 0x00];

    private static ReadOnlySpan<byte> FeaturesHeader => [0x04, 0x00, 0x04, 0x00, 0x2B, 0x00];

    private static ReadOnlySpan<byte> SpeechHeader => [0x04, 0x00, 0x04, 0x00, 0x4B, 0x00, 0x02, 0x00, 0x01];

    /// <summary>
    /// Decodes one whole message. Never throws: bad input gives <see cref="MalformedMessage"/> or
    /// <see cref="UnknownMessage"/>. A <see cref="BleKeysMessage"/> must be disposed by the caller.
    /// </summary>
    public static IPodMessage Decode(ReadOnlySpan<byte> packet)
    {
        if (packet.StartsWith(HandshakeHeader))
        {
            return Handshake;
        }

        if (packet.Length < OpcodeEnd || !packet.StartsWith(MessageHeader))
        {
            return new UnknownMessage(null, packet.Length);
        }

        ushort opcode = BinaryPrimitives.ReadUInt16LittleEndian(packet[OpcodeOffset..OpcodeEnd]);
        IPodMessage? message;
        if (packet.StartsWith(FeaturesHeader))
        {
            message = Features;
        }
        else if (packet.StartsWith(BatteryMessage.Header))
        {
            message = BatteryMessage.Parse(packet);
        }
        else if (packet.StartsWith(EarMessage.Header))
        {
            message = EarMessage.Parse(packet);
        }
        else if (packet.StartsWith(ControlCommand.Header))
        {
            message = ControlCommand.Parse(packet);
        }
        else if (packet.StartsWith(SpeechHeader))
        {
            message = ParseSpeech(packet);
        }
        else if (packet.StartsWith(MetadataMessage.Header))
        {
            message = MetadataMessage.Parse(packet);
        }
        else if (packet.StartsWith(BleKeysMessage.Header))
        {
            message = BleKeysMessage.Parse(packet);
        }
        else
        {
            message = new UnknownMessage(opcode, packet.Length);
        }

        return message ?? new MalformedMessage(opcode, packet.Length);
    }

    private static SpeechMessage? ParseSpeech(ReadOnlySpan<byte> packet)
    {
        if (packet.Length != SpeechHeader.Length + 1)
        {
            return null;
        }

        // Higher levels are the AirPods ramping the volume back up after speech.
        bool speaking = packet[SpeechHeader.Length] is 0x01 or 0x02;
        return new SpeechMessage(speaking ? SpeechActivity.Speaking : SpeechActivity.NotSpeaking);
    }
}
