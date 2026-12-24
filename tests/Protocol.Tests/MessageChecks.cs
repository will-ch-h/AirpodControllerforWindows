using AirpodController.Contracts;

namespace AirpodController.Protocol.Tests;

/// <summary>What must hold for the result of decoding any input at all.</summary>
internal static class MessageChecks
{
    public static Type DecodeAndCheck(ReadOnlySpan<byte> packet)
    {
        IPodMessage message = Messages.Decode(packet);
        bool valid = message switch
        {
            HandshakeReply or FeaturesReply => true,
            UnknownMessage m => m.Length == packet.Length,
            MalformedMessage m => m.Length == packet.Length,
            SpeechMessage m => m.Activity is SpeechActivity.Speaking or SpeechActivity.NotSpeaking,
            ModeMessage m => m.Mode is > ListeningMode.Unknown and <= ListeningMode.Adaptive,
            AdaptiveLevelMessage m => m.Level is >= 0 and <= 100,
            ConversationAwarenessMessage or OneBudAncMessage => true,
            EarMessage m => IsValid(m.Primary) && IsValid(m.Secondary),
            BatteryMessage m => IsValid(m),
            MetadataMessage m => TextLength(m) <= packet.Length && m.Name != "" && m.ModelNumber != "",
            BleKeysMessage m => IsValid(m),
            _ => false,
        };

        if (!valid)
        {
            throw new InvalidOperationException($"Decoded an invalid {message.GetType().Name}.");
        }

        return message.GetType();
    }

    private static bool IsValid(PodPlacement placement) => placement is >= PodPlacement.Unknown and <= PodPlacement.InCase;

    private static bool IsValid(BatteryMessage m) =>
        IsValid(m.Headset) && IsValid(m.Left) && IsValid(m.Right) && IsValid(m.Case)
        && (m.Headset ?? m.Left ?? m.Right ?? m.Case) is not null
        && m.Primary switch
        {
            BatteryPart.Headset => m.Headset is not null,
            BatteryPart.Left => m.Left is not null,
            BatteryPart.Right => m.Right is not null,
            null => m.Headset is null && m.Left is null && m.Right is null,
            _ => false,
        };

    private static bool IsValid(BatteryReading? reading) =>
        reading is not { } r
        || (r.Level.Percent is null or (>= 0 and <= 100)
            && r.Level.Charging == (r.Status == BatteryStatus.Charging)
            && (r.Status != BatteryStatus.Disconnected || r.Level.Percent is null));

    private static int TextLength(MetadataMessage m) =>
        (m.Name?.Length ?? 0) + (m.ModelNumber?.Length ?? 0) + (m.Manufacturer?.Length ?? 0);

    private static bool IsValid(BleKeysMessage message)
    {
        using (message)
        {
            return message.Irk.Length == BleKeysMessage.KeyLength
                && message.EncryptionKey.Length == BleKeysMessage.KeyLength;
        }
    }
}
