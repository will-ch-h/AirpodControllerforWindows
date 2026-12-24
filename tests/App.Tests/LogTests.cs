using AirpodController.Contracts;

namespace AirpodController.App.Tests;

[TestClass]
public sealed class LogTests
{
    [TestMethod]
    [DataRow("addr AA:BB:CC:DD:EE:FF end")]
    [DataRow("addr aa-bb-cc-dd-ee-ff end")]
    [DataRow("path dev_aabbccddeeff end")]
    [DataRow("key 00112233445566778899aabbccddeeff end")]
    [DataRow("dump 04 00 04 00 31 00 02 end")]
    [DataRow("dump 0x04, 0x00, 0x04, 0x00, 0x31, 0x00 end")]
    [DataRow("id 5f0c5d0e-0000-4000-8000-aabbccddeeff end")]
    public void Sensitive_shapes_are_removed(string message)
    {
        CapturingLog log = new();
        log.Write(LogLevel.Debug, "test", message);

        string line = log.Lines.Single();
        StringAssert.Contains(line, "[redacted]");
        StringAssert.EndsWith(line, " end");
        Assert.DoesNotContain("ee", line.Replace("end", "", StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("00", line);
    }

    [TestMethod]
    public void Ordinary_text_is_kept()
    {
        CapturingLog log = new();
        log.Write(LogLevel.Info, "test", "Unknown message, opcode 0x31, 24 bytes, retry in 1500 ms");
        Assert.AreEqual("Unknown message, opcode 0x31, 24 bytes, retry in 1500 ms", log.Lines.Single());
    }

    [TestMethod]
    public void Exception_text_is_not_logged()
    {
        CapturingLog log = new();
        log.Write(LogLevel.Error, "test", "Open failed", new IOException("secret path"));
        Assert.DoesNotContain("secret", log.Lines.Single());
        StringAssert.Contains(log.Lines.Single(), "IOException");
    }

    [TestMethod]
    public void State_as_text_leaves_out_the_name_and_container()
    {
        Guid container = Guid.NewGuid();
        PodState state = PodState.Empty with
        {
            Name = "Sam's AirPods",
            ContainerId = container,
            Left = new(85, true),
            Mode = ListeningMode.Adaptive,
        };
        string text = $"{state}";
        Assert.DoesNotContain("Sam", text);
        Assert.DoesNotContain(container.ToString(), text);
        StringAssert.Contains(text, "left 85+");
        StringAssert.Contains(text, "mode Adaptive");
    }

    [TestMethod]
    public void Default_log_is_off() => Assert.IsFalse(Log.None.IsEnabled);

    private sealed class CapturingLog : Log
    {
        public List<string> Lines { get; } = [];

        protected override void WriteScrubbed(LogLevel level, string area, string message) => Lines.Add(message);
    }
}
