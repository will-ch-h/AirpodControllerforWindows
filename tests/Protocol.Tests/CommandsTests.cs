using System.Text;
using AirpodController.Contracts;
using static AirpodController.Protocol.Tests.Samples;

namespace AirpodController.Protocol.Tests;

[TestClass]
public sealed class CommandsTests
{
    [TestMethod]
    public void Fixed_messages_match_the_old_app()
    {
        Assert.AreEqual("00000400010002000000000000000000", Convert.ToHexString(Commands.Handshake));
        Assert.AreEqual("040004004D00FF00000000000000", Convert.ToHexString(Commands.SetFeatures));
        Assert.AreEqual("040004000F00FFFFFFFFFF", Convert.ToHexString(Commands.Subscribe));
        Assert.AreEqual("0400040030000500", Convert.ToHexString(Commands.RequestBleKeys));
    }

    [TestMethod]
    [DataRow(ListeningMode.Off, "0400040009000D01000000")]
    [DataRow(ListeningMode.NoiseCancellation, "0400040009000D02000000")]
    [DataRow(ListeningMode.Transparency, "0400040009000D03000000")]
    [DataRow(ListeningMode.Adaptive, "0400040009000D04000000")]
    public void Mode_round_trips(ListeningMode mode, string expected)
    {
        Assert.IsTrue(Commands.TrySetMode(mode, out byte[]? packet));
        Assert.AreEqual(expected, Convert.ToHexString(packet));
        Assert.AreEqual(mode, Decode<ModeMessage>(packet).Mode);
    }

    [TestMethod]
    [DataRow(ListeningMode.Unknown)]
    [DataRow((ListeningMode)5)]
    [DataRow((ListeningMode)(-1))]
    public void Invalid_mode_is_refused(ListeningMode mode)
    {
        Assert.IsFalse(Commands.TrySetMode(mode, out byte[]? packet));
        Assert.IsNull(packet);
    }

    [TestMethod]
    public void Every_adaptive_level_round_trips()
    {
        for (int level = 0; level <= 100; level++)
        {
            Assert.IsTrue(Commands.TrySetAdaptiveLevel(level, out byte[]? packet));
            Assert.AreEqual($"0400040009002E{level:X2}000000", Convert.ToHexString(packet));
            Assert.AreEqual(level, Decode<AdaptiveLevelMessage>(packet).Level);
        }
    }

    [TestMethod]
    [DataRow(-1)]
    [DataRow(101)]
    [DataRow(256)]
    [DataRow(int.MinValue)]
    [DataRow(int.MaxValue)]
    public void Invalid_adaptive_level_is_refused(int level) =>
        Assert.IsFalse(Commands.TrySetAdaptiveLevel(level, out _));

    [TestMethod]
    [DataRow(true, "01")]
    [DataRow(false, "02")]
    public void Switches_round_trip(bool enabled, string value)
    {
        byte[] awareness = Commands.SetConversationAwareness(enabled);
        Assert.AreEqual($"04000400090028{value}000000", Convert.ToHexString(awareness));
        Assert.AreEqual(enabled, Decode<ConversationAwarenessMessage>(awareness).Enabled);

        byte[] oneBud = Commands.SetOneBudAnc(enabled);
        Assert.AreEqual($"0400040009001B{value}000000", Convert.ToHexString(oneBud));
        Assert.AreEqual(enabled, Decode<OneBudAncMessage>(oneBud).Enabled);
    }

    [TestMethod]
    [DataRow("04000400 0900", DisplayName = "No id")]
    [DataRow("04000400 0900 0D", DisplayName = "No value")]
    [DataRow("04000400 0900 0D 00 000000")]
    [DataRow("04000400 0900 0D 05 000000")]
    [DataRow("04000400 0900 1B 00 000000")]
    [DataRow("04000400 0900 1B 03 000000")]
    [DataRow("04000400 0900 28 00 000000")]
    [DataRow("04000400 0900 28 FF 000000")]
    [DataRow("04000400 0900 2E 65 000000")]
    public void Received_settings_with_bad_values_are_refused(string hex) => Decode<MalformedMessage>(hex);

    [TestMethod]
    public void A_setting_needs_only_its_value_byte() =>
        Assert.AreEqual(ListeningMode.Off, Decode<ModeMessage>("04000400 0900 0D 01").Mode);

    [TestMethod]
    [DataRow("Pods")]
    [DataRow("Zoë 🎧")]
    [DataRow("12345678901234567890123456789012")]
    [DataRow("漢漢漢漢漢漢漢漢漢漢漢漢漢漢漢漢漢漢漢漢漢漢漢漢漢漢漢漢漢漢漢漢")]
    public void Rename_carries_the_utf8_length_and_name(string name)
    {
        Assert.IsTrue(Commands.TryRename(name, out byte[]? packet));
        byte[] utf8 = Encoding.UTF8.GetBytes(name);
        byte[] expected = [0x04, 0x00, 0x04, 0x00, 0x1A, 0x00, 0x01, (byte)utf8.Length, 0x00, .. utf8];
        CollectionAssert.AreEqual(expected, packet);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow("123456789012345678901234567890123")]
    [DataRow("a\0b")]
    [DataRow("a\nb")]
    [DataRow("a\u0085b")]
    public void Invalid_names_are_refused(string? name)
    {
        Assert.IsFalse(Commands.TryRename(name, out byte[]? packet));
        Assert.IsNull(packet);
    }

    // Built at run time because a lone surrogate cannot survive as test data.
    [TestMethod]
    public void Names_with_broken_surrogates_are_refused()
    {
        Assert.IsFalse(Commands.TryRename("a" + (char)0xD83C, out _));
        Assert.IsFalse(Commands.TryRename((char)0xDFA7 + "a", out _));
    }
}
