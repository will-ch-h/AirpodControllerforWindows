using System.Text;

[assembly: Parallelize(Scope = ExecutionScope.MethodLevel)]

namespace AirpodController.Protocol.Tests;

/// <summary>Valid messages from the protocol docs, with made-up keys and nothing that identifies a device.</summary>
internal static class Samples
{
    public const string FakeIrk = "A1A2A3A4A5A6A7A8A9AAABACADAEAFB0";
    public const string FakeEncryptionKey = "C1C2C3C4C5C6C7C8C9CACBCCCDCECFD0";
    public const string FakeSerial = "FAKESERIAL01";

    public static readonly byte[] HandshakeReply = Hex("01000400 00000100 00000000 00000000 0000");
    public static readonly byte[] FeaturesReply = Hex("04000400 2B00 0100");
    public static readonly byte[] Battery = Hex("04000400 0400 03 0201640201 0401630101 0801110201");
    public static readonly byte[] BatteryTwoParts = Hex("04000400 0400 02 0401500201 02014B0201");
    public static readonly byte[] BatteryHeadset = Hex("04000400 0400 01 01014B0201");
    public static readonly byte[] Ear = Hex("04000400 0600 00 01");
    public static readonly byte[] Speech = Hex("04000400 4B00 020001 01");
    public static readonly byte[] Mode = Hex("04000400 0900 0D 02 000000");
    public static readonly byte[] OneBudAnc = Hex("04000400 0900 1B 01 000000");
    public static readonly byte[] ConversationAwareness = Hex("04000400 0900 28 02 000000");
    public static readonly byte[] AdaptiveLevel = Hex("04000400 0900 2E 32 000000");
    public static readonly byte[] Metadata = MetadataWith($"AirPods Pro\0A3048\0Apple Inc.\0{FakeSerial}\0");
    public static readonly byte[] BleKeys = Hex($"04000400 3100 02 01001000 {FakeIrk} 04001000 {FakeEncryptionKey}");

    public static readonly byte[][] All =
    [
        HandshakeReply, FeaturesReply, Battery, BatteryTwoParts, BatteryHeadset, Ear, Speech, Mode, OneBudAnc,
        ConversationAwareness, AdaptiveLevel, Metadata, BleKeys,
    ];

    public static byte[] Hex(string text) =>
        Convert.FromHexString(text.Replace(" ", "", StringComparison.Ordinal));

    public static byte[] MetadataWith(string strings) =>
        [.. Hex("04000400 1D 0002D5000400"), .. Encoding.UTF8.GetBytes(strings)];

    public static T Decode<T>(byte[] packet)
        where T : class, IPodMessage
    {
        IPodMessage message = Messages.Decode(packet);
        Assert.IsInstanceOfType<T>(message);
        return (T)message;
    }

    public static T Decode<T>(string hex)
        where T : class, IPodMessage => Decode<T>(Hex(hex));
}
