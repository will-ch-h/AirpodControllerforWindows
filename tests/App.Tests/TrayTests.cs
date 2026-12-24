using AirpodController.App.Tray;
using AirpodController.Contracts;
using AirpodController.Contracts.Testing;

namespace AirpodController.App.Tests;

[TestClass]
public sealed class TrayTests
{
    private readonly List<string> _calls = [];

    public required TestContext TestContext { get; init; }

    [TestMethod]
    [DataRow("Adaptive", ListeningMode.Adaptive)]
    [DataRow("Transparency", ListeningMode.Transparency)]
    [DataRow("Off", ListeningMode.Off)]
    public async Task Mode_item_changes_the_mode_and_the_check_follows_the_report(string text, ListeningMode mode)
    {
        (FakePodSession session, ManualClock clock) = await StartAsync(FakeScenario.Connect);
        await using var _ = session;
        Assert.IsTrue(Item(session, "Noise cancellation").IsChecked);

        Task command = Item(session, text).Invoke();
        Assert.IsFalse(Item(session, text).IsChecked);
        clock.Advance(FakePodSession.EchoDelay);
        await command;

        Assert.AreEqual(mode, session.Current.Mode);
        Assert.IsTrue(Item(session, text).IsChecked);
        Assert.IsFalse(Item(session, "Noise cancellation").IsChecked);
    }

    [TestMethod]
    public async Task Noise_cancellation_item_changes_the_mode()
    {
        (FakePodSession session, ManualClock clock) = await StartAsync(FakeScenario.ModeChangedOnStem);
        await using var _ = session;
        Assert.IsTrue(Item(session, "Transparency").IsChecked);

        Task command = Item(session, "Noise cancellation").Invoke();
        clock.Advance(FakePodSession.EchoDelay);
        await command;
        Assert.AreEqual(ListeningMode.NoiseCancellation, session.Current.Mode);
    }

    [TestMethod]
    public async Task Conversation_awareness_item_toggles_both_ways()
    {
        (FakePodSession session, ManualClock clock) = await StartAsync(FakeScenario.Connect);
        await using var _ = session;

        foreach (bool expected in new[] { false, true })
        {
            Task command = Item(session, "Conversation Awareness").Invoke();
            clock.Advance(FakePodSession.EchoDelay);
            await command;
            Assert.AreEqual(expected, session.Current.ConversationAwareness);
            Assert.AreEqual(expected, Item(session, "Conversation Awareness").IsChecked);
        }
    }

    [TestMethod]
    public async Task Open_settings_and_quit_call_their_actions()
    {
        (FakePodSession session, _) = await StartAsync(FakeScenario.NoDriver);
        await using (session)
        {
            await Item(session, "Open").Invoke();
            await Item(session, "Settings").Invoke();
            await Item(session, "Quit").Invoke();
            Assert.AreEqual("open, settings, quit", string.Join(", ", _calls));
        }
    }

    [TestMethod]
    [DataRow(FakeScenario.NoDriver)]
    [DataRow(FakeScenario.BleOnly)]
    [DataRow(FakeScenario.DropWhileSpeaking)]
    public async Task Only_app_items_are_enabled_without_a_control_channel(FakeScenario scenario)
    {
        (FakePodSession session, _) = await StartAsync(scenario);
        await using (session)
        {
            Assert.AreEqual(
                "Open, Settings, Quit",
                string.Join(", ", Items(session).Where(i => i.IsEnabled).Select(i => i.Text)));
        }
    }

    [TestMethod]
    [DataRow(FakeScenario.Connect, "My AirPods\nLeft 85%, right 80%, case 60%")]
    [DataRow(FakeScenario.Headset, "My AirPods Max\nBattery 75%")]
    [DataRow(FakeScenario.BleOnly, "My AirPods\nLeft 80%, right 70%, case --")]
    [DataRow(FakeScenario.NoDriver, "AirPods\nDriver not installed")]
    [DataRow(FakeScenario.DropWhileSpeaking, "My AirPods\nNot connected")]
    public async Task Tooltip_describes_the_state(FakeScenario scenario, string expected)
    {
        (FakePodSession session, _) = await StartAsync(scenario);
        await using (session)
        {
            Assert.AreEqual(expected, TrayText.Tooltip(session.Current));
        }
    }

    [TestMethod]
    [DataRow("a\nb\0c", "abc")]
    [DataRow("evil\u202Etxt", "eviltxt")]
    [DataRow("\u202E\n", "AirPods")]
    [DataRow("  ", "AirPods")]
    [DataRow(null, "AirPods")]
    public void Hostile_names_are_cleaned(string? name, string expected) =>
        Assert.AreEqual(expected, TrayText.CleanName(name));

    [TestMethod]
    public void Name_made_of_stacked_marks_is_replaced() =>
        Assert.AreEqual("AirPods", TrayText.CleanName("a" + new string('\u0301', 500)));

    [TestMethod]
    public void Long_names_fit_and_never_split_an_emoji()
    {
        PodState state = PodState.Empty with
        {
            Link = LinkState.Connected,
            Name = string.Concat(Enumerable.Repeat("👩‍💻", 100)),
            Left = new(100, true),
            Right = new(100, true),
            Case = new(100, true),
        };
        string tooltip = TrayText.Tooltip(state);
        Assert.IsLessThanOrEqualTo(TrayText.MaxLength, tooltip.Length);
        StringAssert.Contains(tooltip, "👩‍💻…\nLeft 100%, right 100%, case 100%");
    }

    private async Task<(FakePodSession Session, ManualClock Clock)> StartAsync(FakeScenario scenario)
    {
        ManualClock clock = new();
        FakePodSession session = new(scenario, clock);
        await session.StartAsync(TestContext.CancellationToken);
        clock.Advance(TimeSpan.FromMinutes(1));
        return (session, clock);
    }

    private TrayMenuItem[] Items(FakePodSession session) =>
        [.. TrayMenuModel.Build(
            session,
            new(() => _calls.Add("open"), () => _calls.Add("settings"), () => _calls.Add("quit"))).SelectMany(g => g)];

    private TrayMenuItem Item(FakePodSession session, string text) => Items(session).Single(i => i.Text == text);
}
