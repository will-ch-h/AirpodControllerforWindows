using AirpodController.Contracts;
using static AirpodController.Protocol.Tests.Samples;

namespace AirpodController.Protocol.Tests;

[TestClass]
public sealed class BatteryMessageTests
{
    [TestMethod]
    public void All_three_parts_are_read()
    {
        BatteryMessage message = Decode<BatteryMessage>(Battery);
        Assert.AreEqual(new BatteryReading(BatteryStatus.Discharging, new(100, false)), message.Right);
        Assert.AreEqual(new BatteryReading(BatteryStatus.Charging, new(99, true)), message.Left);
        Assert.AreEqual(new BatteryReading(BatteryStatus.Discharging, new(17, false)), message.Case);
        Assert.IsNull(message.Headset);
        Assert.AreEqual(BatteryPart.Right, message.Primary);
    }

    [TestMethod]
    public void Two_parts_are_accepted()
    {
        BatteryMessage message = Decode<BatteryMessage>(BatteryTwoParts);
        Assert.AreEqual(80, message.Left?.Level.Percent);
        Assert.AreEqual(75, message.Right?.Level.Percent);
        Assert.IsNull(message.Case);
        Assert.AreEqual(BatteryPart.Left, message.Primary);
    }

    [TestMethod]
    public void Headset_is_read()
    {
        BatteryMessage message = Decode<BatteryMessage>(BatteryHeadset);
        Assert.AreEqual(new BatteryReading(BatteryStatus.Discharging, new(75, false)), message.Headset);
        Assert.AreEqual(BatteryPart.Headset, message.Primary);
    }

    [TestMethod]
    [DataRow("0801110201 0201640201 0401630101", BatteryPart.Right)]
    [DataRow("0401000401 0201640201 0801110201", BatteryPart.Left)]
    public void Primary_is_the_first_pod_even_after_the_case_or_when_disconnected(string parts, BatteryPart expected) =>
        Assert.AreEqual(expected, Decode<BatteryMessage>("04000400 0400 03" + parts).Primary);

    [TestMethod]
    public void Case_alone_has_no_primary() =>
        Assert.IsNull(Decode<BatteryMessage>("04000400 0400 01 0801110201").Primary);

    [TestMethod]
    [DataRow("0001", BatteryStatus.Charging, 0, true)]
    [DataRow("0002", BatteryStatus.Discharging, 0, false)]
    [DataRow("6402", BatteryStatus.Discharging, 100, false)]
    [DataRow("6502", BatteryStatus.Discharging, null, false)]
    [DataRow("7F01", BatteryStatus.Charging, null, true)]
    [DataRow("FF02", BatteryStatus.Discharging, null, false)]
    [DataRow("0004", BatteryStatus.Disconnected, null, false)]
    [DataRow("3204", BatteryStatus.Disconnected, null, false)]
    [DataRow("0000", BatteryStatus.Unknown, null, false)]
    [DataRow("3200", BatteryStatus.Unknown, 50, false)]
    [DataRow("3205", BatteryStatus.Unknown, 50, false)]
    public void Unknown_levels_are_null(string levelAndStatus, BatteryStatus status, int? percent, bool charging) =>
        Assert.AreEqual(
            new BatteryReading(status, new(percent, charging)),
            Decode<BatteryMessage>($"04000400 0400 01 0401{levelAndStatus}01").Left);

    [TestMethod]
    [DataRow("", DisplayName = "No count")]
    [DataRow("00", DisplayName = "Zero parts")]
    [DataRow("01", DisplayName = "Count without parts")]
    [DataRow("03 0201640201 0401630101", DisplayName = "Count too high")]
    [DataRow("01 0201640201 0401630101", DisplayName = "Count too low")]
    [DataRow("01 0201640201 00", DisplayName = "Trailing byte")]
    [DataRow("04 0101640201 0201640201 0401630101 0801110201", DisplayName = "Four parts")]
    [DataRow("FF 0201640201", DisplayName = "Huge count")]
    [DataRow("01 0301640201", DisplayName = "Unknown part")]
    [DataRow("02 0201640201 0201630101", DisplayName = "Same part twice")]
    [DataRow("01 0200640201", DisplayName = "Bad spacer")]
    [DataRow("01 0201640200", DisplayName = "Bad end")]
    public void Invalid_messages_are_refused(string body) => Decode<MalformedMessage>("04000400 0400" + body);
}
