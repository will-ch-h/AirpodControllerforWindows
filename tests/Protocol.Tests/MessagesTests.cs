using System.Reflection;
using AirpodController.Contracts;
using static AirpodController.Protocol.Tests.Samples;

namespace AirpodController.Protocol.Tests;

[TestClass]
public sealed class MessagesTests
{
    [TestMethod]
    public void Handshake_and_features_replies_are_recognised()
    {
        Decode<HandshakeReply>(Samples.HandshakeReply);
        Decode<HandshakeReply>("01000400");
        Decode<FeaturesReply>(Samples.FeaturesReply);
        Decode<FeaturesReply>("040004002B00");
    }

    [TestMethod]
    [DataRow("", null)]
    [DataRow("04", null)]
    [DataRow("0400040004", null)]
    [DataRow("00010000", null)]
    [DataRow("FFFFFFFFFFFFFFFF", null)]
    [DataRow("040004001900010203", 0x0019)]
    [DataRow("04000400FF7F", 0x7FFF)]
    [DataRow("0400040009002C01010000", 0x0009)]
    [DataRow("040004004B000300010100", 0x004B)]
    [DataRow("0400040031000101001000", 0x0031)]
    public void Unknown_messages_give_only_opcode_and_length(string hex, int? opcode)
    {
        UnknownMessage message = Decode<UnknownMessage>(hex);
        Assert.AreEqual(new UnknownMessage((ushort?)opcode, hex.Length / 2), message);
    }

    [TestMethod]
    [DataRow("01", SpeechActivity.Speaking)]
    [DataRow("02", SpeechActivity.Speaking)]
    [DataRow("00", SpeechActivity.NotSpeaking)]
    [DataRow("03", SpeechActivity.NotSpeaking)]
    [DataRow("05", SpeechActivity.NotSpeaking)]
    [DataRow("09", SpeechActivity.NotSpeaking)]
    [DataRow("FF", SpeechActivity.NotSpeaking)]
    public void Speech_level_is_mapped(string level, SpeechActivity expected) =>
        Assert.AreEqual(expected, Decode<SpeechMessage>("04000400 4B00 020001" + level).Activity);

    [TestMethod]
    [DataRow("00", PodPlacement.InEar)]
    [DataRow("01", PodPlacement.OutOfEar)]
    [DataRow("02", PodPlacement.InCase)]
    [DataRow("03", PodPlacement.Unknown)]
    [DataRow("FF", PodPlacement.Unknown)]
    public void Ear_state_is_mapped_for_each_pod(string value, PodPlacement expected)
    {
        Assert.AreEqual(new EarMessage(expected, PodPlacement.InCase), Decode<EarMessage>($"04000400 0600 {value} 02"));
        Assert.AreEqual(new EarMessage(PodPlacement.InCase, expected), Decode<EarMessage>($"04000400 0600 02 {value}"));
    }

    [TestMethod]
    [DataRow("04000400 0600")]
    [DataRow("04000400 0600 00")]
    [DataRow("04000400 0600 00 00 00")]
    [DataRow("04000400 4B00 020001")]
    [DataRow("04000400 4B00 020001 01 00")]
    public void Ear_and_speech_with_the_wrong_length_are_refused(string hex) => Decode<MalformedMessage>(hex);

    [TestMethod]
    public void Every_truncation_and_every_single_byte_change_is_safe()
    {
        foreach (byte[] sample in Samples.All)
        {
            for (int length = 0; length <= sample.Length; length++)
            {
                MessageChecks.DecodeAndCheck(sample.AsSpan(0, length));
            }

            for (int i = 0; i < sample.Length; i++)
            {
                byte[] changed = [.. sample];
                for (int value = 0; value <= byte.MaxValue; value++)
                {
                    changed[i] = (byte)value;
                    MessageChecks.DecodeAndCheck(changed);
                }
            }
        }
    }

    [TestMethod]
    public void Metadata_strings_are_read()
    {
        MetadataMessage message = Decode<MetadataMessage>(Samples.Metadata);
        Assert.AreEqual("AirPods Pro", message.Name);
        Assert.AreEqual("A3048", message.ModelNumber);
        Assert.AreEqual("Apple Inc.", message.Manufacturer);
        Assert.AreEqual(PodModel.AirPodsPro2UsbC, message.Model);
    }

    [TestMethod]
    [DataRow("", null, null, null)]
    [DataRow("Pods", "Pods", null, null)]
    [DataRow("Pods\0A9999", "Pods", "A9999", null)]
    [DataRow("\0\0Apple Inc.", null, null, "Apple Inc.")]
    [DataRow("Zoë 🎧\0A2084\0", "Zoë 🎧", "A2084", null)]
    public void Metadata_with_missing_strings_gives_null(
        string strings, string? name, string? modelNumber, string? manufacturer)
    {
        MetadataMessage message = Decode<MetadataMessage>(MetadataWith(strings));
        Assert.AreEqual(name, message.Name);
        Assert.AreEqual(modelNumber, message.ModelNumber);
        Assert.AreEqual(manufacturer, message.Manufacturer);
    }

    [TestMethod]
    public void Metadata_with_invalid_utf8_is_replaced_not_thrown() =>
        Assert.AreEqual("A\uFFFDB", Decode<MetadataMessage>([.. MetadataWith("A"), 0xFF, (byte)'B', 0]).Name);

    [TestMethod]
    [DataRow("04000400 1D00")]
    [DataRow("04000400 1D 0002D50004")]
    public void Metadata_that_is_too_short_is_refused(string hex) => Decode<MalformedMessage>(hex);

    [TestMethod]
    public void Metadata_text_is_never_printed()
    {
        string text = Decode<MetadataMessage>(Samples.Metadata).ToString();
        Assert.AreEqual("MetadataMessage { Model = AirPodsPro2UsbC }", text);
    }

    [TestMethod]
    [DataRow("A1523", PodModel.AirPods1)]
    [DataRow("A1722", PodModel.AirPods1)]
    [DataRow("A2032", PodModel.AirPods2)]
    [DataRow("A2031", PodModel.AirPods2)]
    [DataRow("A2084", PodModel.AirPodsPro)]
    [DataRow("A2083", PodModel.AirPodsPro)]
    [DataRow("A2096", PodModel.AirPodsMaxLightning)]
    [DataRow("A3184", PodModel.AirPodsMaxUsbC)]
    [DataRow("A2565", PodModel.AirPods3)]
    [DataRow("A2564", PodModel.AirPods3)]
    [DataRow("A3047", PodModel.AirPodsPro2UsbC)]
    [DataRow("A3048", PodModel.AirPodsPro2UsbC)]
    [DataRow("A3049", PodModel.AirPodsPro2UsbC)]
    [DataRow("A2931", PodModel.AirPodsPro2Lightning)]
    [DataRow("A2699", PodModel.AirPodsPro2Lightning)]
    [DataRow("A2698", PodModel.AirPodsPro2Lightning)]
    [DataRow("A3053", PodModel.AirPods4)]
    [DataRow("A3050", PodModel.AirPods4)]
    [DataRow("A3054", PodModel.AirPods4)]
    [DataRow("A3056", PodModel.AirPods4Anc)]
    [DataRow("A3055", PodModel.AirPods4Anc)]
    [DataRow("A3057", PodModel.AirPods4Anc)]
    [DataRow("a3048", PodModel.Unknown)]
    [DataRow("", PodModel.Unknown)]
    [DataRow(null, PodModel.Unknown)]
    public void Model_numbers_are_mapped(string? number, PodModel expected) =>
        Assert.AreEqual(expected, PodModels.FromModelNumber(number));

    [TestMethod]
    public void Ble_keys_are_read()
    {
        using BleKeysMessage keys = Decode<BleKeysMessage>(Samples.BleKeys);
        Assert.AreEqual(FakeIrk, Convert.ToHexString(keys.Irk));
        Assert.AreEqual(FakeEncryptionKey, Convert.ToHexString(keys.EncryptionKey));
    }

    [TestMethod]
    [DataRow(7, 0x02)]
    [DataRow(8, 0x01)]
    [DataRow(9, 0x0F)]
    [DataRow(9, 0x11)]
    [DataRow(27, 0x01)]
    [DataRow(28, 0x01)]
    [DataRow(29, 0xFF)]
    public void Ble_keys_with_a_wrong_type_or_length_are_refused(int offset, int value)
    {
        byte[] packet = [.. Samples.BleKeys];
        packet[offset] = (byte)value;
        Decode<MalformedMessage>(packet);
    }

    [TestMethod]
    public void Ble_keys_that_are_truncated_are_refused() =>
        Decode<MalformedMessage>(Samples.BleKeys[..^1]);

    [TestMethod]
    public void Ble_keys_are_never_printed()
    {
        using BleKeysMessage keys = Decode<BleKeysMessage>(Samples.BleKeys);
        Assert.AreEqual("BleKeysMessage { [redacted] }", keys.ToString());
        Assert.AreEqual("BleKeysMessage { [redacted] }", $"{(IPodMessage)keys}");
    }

    [TestMethod]
    public void Ble_keys_are_erased_on_dispose()
    {
        BleKeysMessage keys = Decode<BleKeysMessage>(Samples.BleKeys);
        byte[][] buffers = [.. typeof(BleKeysMessage)
            .GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
            .Select(field => field.GetValue(keys))
            .OfType<byte[]>()];
        Assert.HasCount(2, buffers);
        Assert.IsTrue(buffers.All(buffer => buffer.Any(b => b != 0)));

        keys.Dispose();

        Assert.IsTrue(buffers.All(buffer => buffer.All(b => b == 0)));
        Assert.ThrowsExactly<ObjectDisposedException>(() => keys.Irk.Length);
        Assert.ThrowsExactly<ObjectDisposedException>(() => keys.EncryptionKey.Length);
    }
}
