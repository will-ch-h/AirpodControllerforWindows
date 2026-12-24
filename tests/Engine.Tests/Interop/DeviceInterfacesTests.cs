using System.Runtime.InteropServices;
using AirpodController.Engine.Interop;

namespace AirpodController.Engine.Tests.Interop;

/// <summary>Read-only queries about disks, which every PC has. Never asks about the AirPods or opens a device.</summary>
[TestClass]
public sealed class DeviceInterfacesTests
{
    private static readonly Guid Disks = new("53f56307-b6bf-11d0-94f2-00a0c91efb8b");

    [TestMethod]
    public void Lists_present_interfaces_with_their_container()
    {
        DeviceInterfaces disks = new(Disks);
        IReadOnlyList<string>? paths = disks.ListPresent();
        Assert.IsNotNull(paths);
        Assert.IsNotEmpty(paths);
        foreach (string path in paths)
        {
            Assert.StartsWith(@"\\?\", path);
            Assert.IsNotNull(disks.FindContainerId(path));
        }
    }

    [TestMethod]
    public void Unknown_class_and_path_give_nothing()
    {
        DeviceInterfaces none = new(new Guid("0f2a3a52-6f0e-4a0b-9a44-5d0c4a1b7e11"));
        Assert.AreEqual(0, none.ListPresent()?.Count);
        Assert.IsNull(none.FindContainerId(@"\\?\nothing#here"));
        Assert.IsNull(none.FindContainerId(""));
    }

    [TestMethod]
    public void Subscribes_and_unsubscribes()
    {
        IDisposable? subscription = new DeviceInterfaces(Disks).Subscribe((_, _) => { });
        Assert.IsNotNull(subscription);
        subscription.Dispose();
        subscription.Dispose();
    }

    [TestMethod]
    [DataRow("", "")]
    [DataRow("\0", "")]
    [DataRow("a\0bc\0\0", "a,bc")]
    [DataRow("a\0\0b\0", "a")]
    [DataRow("a\0unterminated", "a")]
    public void Lists_are_split_safely(string list, string expected) =>
        Assert.AreEqual(expected, string.Join(',', DeviceInterfaces.ParseList(list)));

    [TestMethod]
    public void Notification_path_is_read_only_when_complete()
    {
        byte[] data = [.. new byte[24], .. MemoryMarshal.AsBytes("path\0".AsSpan())];
        Assert.AreEqual("path", DeviceInterfaces.ReadPath(data));
        for (int length = 0; length < data.Length; length++)
        {
            Assert.IsNull(DeviceInterfaces.ReadPath(data.AsSpan(0, length)));
        }

        data[0] = 1; // another kind of event
        Assert.IsNull(DeviceInterfaces.ReadPath(data));
    }
}
